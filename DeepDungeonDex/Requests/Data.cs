using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DeepDungeonDex;

public partial class Requests : IDisposable
{
    private readonly CancellationTokenSource _token = new();
    // _token.Token 在 _token.Dispose() 之後讀取會擲例外；背景工作一律用這份建構時抄下的。
    private readonly CancellationToken _stop;
    // 進行中的 RefreshFileList／RefreshLang 數；Dispose 等它歸零才放掉 Client 並讓 Handler 被收掉。
    private int _activeRefreshes;
    private int _langLoopStarted;
    private int _disposed;
    private readonly Regex _percentRegex = new("(%%)|(%)", RegexOptions.Compiled);
    private IPluginLog _log;
    // 成功載入過（下載或內嵌都算）的路徑。內嵌備援只給「從沒載入過」的路徑用：
    // 載入過之後的暫時失敗沿用記憶體裡的資料，不拿隨版釘死的舊快照蓋掉。
    private readonly ConcurrentDictionary<string, byte> _loadedPaths = new();
    private int _sourceAnnounced;
    private static readonly string SourceHost = new Uri(BaseUrl).Host;

    // CreateGitHubHttpClient() 回的 client 擁有權在呼叫端 => Dispose() 必須收掉。
    public HttpClient Client;
    // 資料自 host 在本 org 的 data-tc 分支；連不上或解析失敗時見 Fetch 的備援規則。
    public const string BaseUrl = "https://raw.githubusercontent.com/ffxiv-tc-port/MonsterDex/data-tc";
    public TimeSpan CacheTime = TimeSpan.FromHours(6);
    public StorageHandler Handler;
    public bool RequestingData { get; private set; }
    public bool RequestingLang { get; private set; }
    public bool IsRequesting => RequestingData || RequestingLang;
#if RELEASE
    private const bool Debug = false;
#else
    private const bool Debug = true;
#endif

    public Requests(IDalamudPluginInterface pluginInterface, StorageHandler handler, IPluginLog log)
    {
        _stop = _token.Token;
        Client = pluginInterface.CreateGitHubHttpClient();
        Client.DefaultRequestVersion = HttpVersion.Version20;
        Client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MonsterDex", Assembly.GetExecutingAssembly().GetName().Version!.ToString()));
        Handler = handler;
        _log = log;
        RunInBackground(() => RefreshFileList(), "data refresh");
    }

    // 背景工作的例外在這裡被觀察並寫 log，不會變成終結器重擲的 Unobserved exception；取消（卸載）不算失敗。
    internal void RunInBackground(Func<Task> work, string name)
    {
        Task.Run(work).ContinueWith(
            t => _log.Error(t.Exception!.GetBaseException(), $"MonsterDex background {name} stopped unexpectedly"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    public Task<Dictionary<string, string[]>?> GetFileList() =>
        Fetch("index.json", content => JsonConvert.DeserializeObject<Dictionary<string, string[]>>(content));

    public async Task RefreshFileList(bool continuous = true)
    {
        Interlocked.Increment(ref _activeRefreshes);
        try
        {
            _stop.ThrowIfCancellationRequested();
            await RefreshFileListCore(continuous);
        }
        finally
        {
            Interlocked.Decrement(ref _activeRefreshes);
        }
    }

    private async Task RefreshFileListCore(bool continuous)
    {
        do
        {
            RequestingData = true;
            try
            {
                await RefreshFileListOnce();
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                // 這一輪中途擲例外也不能讓迴圈停掉：下一輪照樣重試。
                _log.Error(e, "MonsterDex data refresh round failed");
            }

            if (Interlocked.CompareExchange(ref _langLoopStarted, 1, 0) == 0)
                RunInBackground(() => RefreshLang(), "language refresh");
            RequestingData = false;
            if (!continuous)
                return;
            _log.Verbose($"Refreshing file list in {CacheTime:g}");
            await Task.Delay(CacheTime, _stop);
        } while (!_stop.IsCancellationRequested);
    }

    private async Task RefreshFileListOnce()
    {
        var list = await GetFileList();
        if (list == null)
            return;

        Handler.AddStorage("index.json", list);

        _log.Verbose("Loading Types");
        var types = Assembly.GetExecutingAssembly().GetTypes().Where(t => t.GetInterfaces().Contains(typeof(ILoad))).ToArray();

        foreach (var (className, files) in list)
        {
            var type = types.FirstOrDefault(t => t.Name == className);
            if (type == null)
                continue;
            _log.Verbose($"Loading Files: {files.Length} of Type: {className}");
            foreach (var file in files)
            {
                try
                {
                    _log.Verbose($"Loading File: {file}");
                    var instance = await Fetch(file, content => ((ILoad)Activator.CreateInstance(type)!).Load(content));
                    if (instance != null)
                        Handler.AddStorage(file, instance);
                }
                catch (Exception e)
                {
                    _stop.ThrowIfCancellationRequested();
                    _log.Error(e, $"Failed processing File: {file}");
                }
            }
        }

        // 新的 MobData 沒有備註：語言檔已載入過的話當場補上目前語言的備註，不等下一輪語言更新。
        try
        {
            ChangeLanguage();
        }
        catch (Exception e)
        {
            _log.Error(e, "MonsterDex failed to re-apply descriptions after data refresh");
        }
    }

    /// <summary>
    /// 下載並解析一個資料檔。網路失敗、空內容或解析失敗時：這個路徑從沒載入成功過＝改讀內嵌 data.dat 的同名檔
    /// （一檔一行 Warning）；載入過＝回 null，呼叫端沿用記憶體裡的舊資料。內嵌也沒有＝回 null；內嵌也壞＝擲例外。
    /// </summary>
    internal async Task<T?> Fetch<T>(string url, Func<string, T?> parse) where T : class
    {
        var (content, error) = await GetRemote(url);
        string reason;
        if (content != null)
        {
            try
            {
                if (parse(content) is { } parsed)
                {
                    _loadedPaths.TryAdd(url, 0);
                    return parsed;
                }
                reason = "empty document";
            }
            catch (Exception e)
            {
                _stop.ThrowIfCancellationRequested();
                if (_loadedPaths.ContainsKey(url))
                {
                    _log.Error(e, $"MonsterDex failed to parse {url}, keeping data already loaded");
                    return null;
                }
                reason = $"parse failed: {e.GetType().Name}: {e.Message}";
            }
        }
        else
        {
            reason = error == null ? "empty response" : $"{error.GetType().Name}: {error.Message}";
        }

        if (_loadedPaths.ContainsKey(url))
        {
            _log.Information($"MonsterDex download failed, keeping data already loaded: {url} ({reason})");
            return null;
        }

        _log.Warning($"MonsterDex download from {SourceHost} failed, falling back to bundled data: {url} ({reason})");
        var bundled = await GetFromFile(url);
        if (string.IsNullOrWhiteSpace(bundled))
            return null;
        var fromBundle = parse(bundled);
        if (fromBundle != null)
            _loadedPaths.TryAdd(url, 0);
        return fromBundle;
    }

    // 只負責下載：成功回內容（空白內容當成沒有）；失敗回例外。卸載中直接以取消結束，不寫 log。
    private async Task<(string? Content, Exception? Error)> GetRemote(string url)
    {
#pragma warning disable CS0162 // Unreachable code detected
        if (Debug)
            return (await GetFromFile(url), null);
        try
        {
            _log.Verbose($"Requesting {BaseUrl}/{url}");
            var response = await Client.GetAsync($"{BaseUrl}/{url}", _stop);
            _log.Verbose($"Response: {response.StatusCode}");
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Request: {url}\nFailed with status code {response.StatusCode}");
            if (Interlocked.Exchange(ref _sourceAnnounced, 1) == 0)
                _log.Information($"MonsterDex data source reachable: {SourceHost} (first file: {url})");
            var content = await response.Content.ReadAsStringAsync(_stop);
            return (string.IsNullOrWhiteSpace(content) ? null : content, null);
        }
        catch (Exception e)
        {
            _stop.ThrowIfCancellationRequested();
            return (null, e);
        }
#pragma warning restore CS0162 // Unreachable code detected
    }

    // 會被呼叫兩次：Main.Dispose 先停下載，DisposeDI 之後再呼叫一次。
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _token.Cancel();
        // 下載迴圈會寫 Handler、觸發視窗事件；等它們以取消退出才往下收（設上限，不讓卸載卡住）。
        // _log 刻意不清成 null：背景工作的最後一步可能還要寫 log。
        if (!SpinWait.SpinUntil(() => Volatile.Read(ref _activeRefreshes) == 0, TimeSpan.FromSeconds(3)))
            _log.Warning("MonsterDex background downloads did not stop within 3 s of unloading");
        _token.Dispose();
        DisposeBundle();
        Client.Dispose();
    }
}
