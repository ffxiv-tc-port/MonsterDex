using System.Threading;
using System.Threading.Tasks;

namespace DeepDungeonDex;

public partial class Requests
{
    // 沒有設定檔的新安裝預設用這個語言；依代碼找 locales.json 的索引，不寫死第幾個。
    private const string NewInstallLanguage = "zh-TW";
    private int _localeClampLogged;

    public void ChangeLanguage()
    {
        if (Handler.GetInstance<LocaleKeys>() is not { } locales ||
            Handler.GetInstance("index.json") is not Dictionary<string, string[]> list)
            return;

        var loc = Handler.GetInstance<Configuration>()!.Locale;
        var name = locales.CodeAt(loc);
        if (name == null)
            return;
        if ((uint)loc >= (uint)locales.LocaleDictionary.Count && Interlocked.Exchange(ref _localeClampLogged, 1) == 0)
            _log.Information($"MonsterDex language index {loc} is outside locales.json ({locales.LocaleDictionary.Count} languages), using {name}");
        _log.Verbose($"Changed language to {name} processing MobData descriptions");
        foreach (var (_, files) in list)
        {
            foreach (var path in files)
            {
                if (path == "Territories.yml")
                    continue;
                _log.Verbose($"Loading {path}");
                var mobData = Handler.GetInstance<MobData>(path);
                if (mobData == null)
                    continue;

                _log.Verbose($"Processing MobData descriptions for {path}");
                try
                {
                    _log.Verbose("Loading language file");
                    if (Handler.GetInstance($"{name}/{path}") is not Locale langData)
                        continue;
                    _log.Verbose("Looping through MobData");
                    foreach (var (id, _) in mobData.MobDictionary)
                    {
                        if (!langData.TranslationDictionary.TryGetValue(id.ToString(), out var description))
                            continue;

                        _log.Verbose($"Found description for {id}");
                        mobData.MobDictionary[id].Description = _percentRegex.Replace(description, "%")
                            .Replace("\\n", "\n").Split("\n").Select(t => t.Split(' ')).ToArray();
                    }
                }
                catch (Exception e)
                {
                    _log.Error(e, "");
                }

            }
        }
    }

    public async Task<LocaleKeys?> GetLangFileList()
    {
        try
        {
            _log.Verbose("Getting file list");
            return await Fetch("Localization/locales.json",
                content => JsonConvert.DeserializeObject<Dictionary<string, string>>(content) is { } dict ? new LocaleKeys { LocaleDictionary = dict } : null);
        }
        catch (Exception e)
        {
            _stop.ThrowIfCancellationRequested();
            _log.Error(e, "MonsterDex failed to load locales.json");
            return null;
        }
    }

    public async Task RefreshLang(bool continuous = true)
    {
        Interlocked.Increment(ref _activeRefreshes);
        try
        {
            _stop.ThrowIfCancellationRequested();
            await RefreshLangCore(continuous);
        }
        finally
        {
            Interlocked.Decrement(ref _activeRefreshes);
        }
    }

    private async Task RefreshLangCore(bool continuous)
    {
        do
        {
            RequestingLang = true;
            try
            {
                await RefreshLangOnce();
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                // 這一輪中途擲例外也不能讓語言迴圈停掉（停了之後每次資料更新都會讓備註消失）。
                _log.Error(e, "MonsterDex language refresh round failed");
            }
            RequestingLang = false;
            if (!continuous)
                return;
            _log.Verbose($"Refreshing file list in {CacheTime:g}");
            await Task.Delay(CacheTime, _stop);
        } while (!_stop.IsCancellationRequested);
    }

    private async Task RefreshLangOnce()
    {
        var fileList = await GetLangFileList();
        if (fileList == null)
            return;

        Handler.AddStorage("locales.json", fileList);
        ApplyNewInstallLanguage(fileList);

        _log.Verbose("Getting file list");
        if (Handler.GetInstance("index.json") is not Dictionary<string, string[]> list)
            return;

        // 使用者目前的語言排最前：切語言後最快拿到該語言的檔，其他語言只是備用。
        var cfg = Handler.GetInstance<Configuration>();
        var orderedLangs = fileList.LocaleDictionary.Keys.ToList();
        if (cfg != null && cfg.PrevLocale >= 0 && cfg.PrevLocale < orderedLangs.Count)
        {
            var cur = orderedLangs[cfg.PrevLocale];
            orderedLangs.Remove(cur);
            orderedLangs.Insert(0, cur);
        }
        foreach (var name in orderedLangs)
        {
            await LoadLocaleFile($"{name}/main.yml");
            foreach (var (fileType, files) in list)
            {
                if (fileType == "Territories") continue;

                foreach (var file in files)
                {
                    if (file == "Job.yml")
                        continue;
                    await LoadLocaleFile($"{name}/{file}");
                }
            }
        }

        try
        {
            ChangeLanguage();
        }
        catch (Exception e)
        {
            _log.Error(e, "MonsterDex failed to apply language after language refresh");
        }
    }

    // 一個語言檔壞掉只影響它自己：例外在這裡接住，不中斷其他檔與其他語言。
    private async Task LoadLocaleFile(string path)
    {
        try
        {
            _log.Verbose($"Loading {path}");
            var locale = await Fetch("Localization/" + path,
                content => StorageHandler.Deserializer.Deserialize<Dictionary<string, string>>(content) is { } dict ? new Locale { TranslationDictionary = dict } : null);
            if (locale != null)
                Handler.AddStorage(path, locale);
        }
        catch (Exception e)
        {
            _stop.ThrowIfCancellationRequested();
            _log.Error(e, $"MonsterDex failed processing language file: {path}");
        }
    }

    private void ApplyNewInstallLanguage(LocaleKeys keys)
    {
        var config = Handler.GetInstance<Configuration>();
        if (config is not { IsNewInstall: true })
            return;
        config.IsNewInstall = false;
        var index = keys.IndexOf(NewInstallLanguage);
        if (index < 0)
            return;
        config.Locale = index;
        config.PrevLocale = index;
        _log.Information($"MonsterDex has no config file yet, defaulting language to {NewInstallLanguage} (index {index})");
    }
}
