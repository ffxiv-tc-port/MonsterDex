using System.IO;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace DeepDungeonDex.Storage;

public class StorageHandler : IDisposable
{
    private readonly string _path;
    private static IPluginLog _log = null!;
    private static Font.Font _font = null!;
    // 資料分支先加欄位、插件後發版時，舊版本照樣解析得過（未知欄位略過，不讓整檔失敗）。
    public static IDeserializer Deserializer = new DeserializerBuilder().WithTypeConverter(new YamlStringEnumConverter()).IgnoreUnmatchedProperties().Build();

    // 背景下載寫、主執行緒讀：一律在 lock (Storage) 內存取。刻意不換成 ConcurrentDictionary：
    // 「第一份符合的」取法依賴插入順序，它不保證。
    internal readonly Dictionary<string, object> Storage = new();

    // 在呼叫 AddStorage 的執行緒上同步觸發（多半是背景下載）：處理器只設旗標，實際工作留給框架執行緒。
    public event Action<StorageEventArgs>? StorageChanged;

    public StorageHandler(IDalamudPluginInterface pluginInterface, IChatGui chat, IPluginLog log, Font.Font font)
    {
        _path = pluginInterface.GetPluginConfigDirectory();
        _log = log;
        _font = font;
        AddStorage("config.dat", LoadConfig());
    }

    public void AddStorage(string path, object storage)
    {
        lock (Storage)
            Storage[path] = storage;
        StorageChanged?.Invoke(new StorageEventArgs(storage.GetType()));
    }

    private Configuration LoadConfig()
    {
        var configPath = Path.Combine(_path, "config.json");
        var isNewInstall = !File.Exists(configPath) && !File.Exists(Path.Combine(_path, "config.dat"));
        _log.Verbose("Loading config from {0}", configPath);
    otherFile:
        try
        {
            _log.Verbose("Deserializing config");
            // using：讀壞時 catch 之前就關檔，否則之後存檔換名會撞到還開著的檔。
            using Stream file = new FileStream(configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var binary = new BinaryReader(file);
            var config = new Configuration();
            file.Position = 0;
            byte flags;
            switch (binary.ReadByte())
            {
                case 1:
                    flags = binary.ReadByte();
                    config.ClickThrough = (flags & 1) == 1;
                    config.HideRed = (flags & 2) == 2;
                    config.HideJob = (flags & 4) == 4;
                    config.HideFloor = (flags & 8) == 8;
                    config.HideSpawns = (flags & 16) == 16;
                    config.Debug = (flags & 32) == 32;
                    config.LoadAll = (flags & 64) == 64;
                    config.ShowCorrectionButton = true;
                    config.Locale = binary.ReadInt32();
                    config.FontSize = binary.ReadInt32();
                    config.Opacity = binary.ReadSingle();
                    break;
                case 2:
                    flags = binary.ReadByte();
                    config.ClickThrough = (flags & (1 << 1)) == (1 << 1);
                    config.HideFloor = (flags & (1 << 2)) == (1 << 2);
                    config.HideSpawns = (flags & (1 << 3)) == (1 << 3);
                    config.Debug = (flags & (1 << 4)) == (1 << 4);
                    config.LoadAll = (flags & (1 << 5)) == (1 << 5);
                    config.ShowCorrectionButton = true;
                    config.Locale = binary.ReadInt32();
                    config.FontSize = binary.ReadInt32();
                    config.Opacity = binary.ReadSingle();
                    break;
                case 3:
                    flags = binary.ReadByte();
                    config.ClickThrough = (flags & (1 << 1)) == (1 << 1);
                    config.HideFloor = (flags & (1 << 2)) == (1 << 2);
                    config.HideSpawns = (flags & (1 << 3)) == (1 << 3);
                    config.Debug = (flags & (1 << 4)) == (1 << 4);
                    config.LoadAll = (flags & (1 << 5)) == (1 << 5);
                    config.ShowCorrectionButton = true;
                    config.EnabledContentTypes = (ContentType)binary.ReadUInt32();
                    config.Locale = binary.ReadInt32();
                    config.FontSize = binary.ReadInt32();
                    config.Opacity = binary.ReadSingle();
                    break;
                case 4:
                    flags = binary.ReadByte();
                    config.ClickThrough = (flags & (1 << 1)) == (1 << 1);
                    config.HideFloor = (flags & (1 << 2)) == (1 << 2);
                    config.HideSpawns = (flags & (1 << 3)) == (1 << 3);
                    config.Debug = (flags & (1 << 4)) == (1 << 4);
                    config.LoadAll = (flags & (1 << 5)) == (1 << 5);
                    config.ShowCorrectionButton = (flags & (1 << 6)) == (1 << 6);
                    config.EnabledContentTypes = (ContentType)binary.ReadUInt32();
                    config.Locale = binary.ReadInt32();
                    config.FontSize = binary.ReadInt32();
                    config.Opacity = binary.ReadSingle();
                    break;
                default:
                    throw new Exception("Invalid config version");
            }
            binary.Close();
            file.Close();
            config.PrevLocale = config.Locale;
            _font.RegisterNewBuild(config.FontSize);
            return config;
        }
        catch (Exception e)
        {
            if (!configPath.EndsWith(".dat"))
            {
                _log.Verbose("Failed to find old config file checking new file.");
                configPath = Path.Combine(_path, "config.dat");
                goto otherFile;
            }
            if (File.Exists(configPath))
                ConfigFileSafety.BackupUnreadable(configPath, $"讀取失敗（{e.GetType().Name}: {e.Message}），這次全部設定使用預設值", s => _log.Information("{Message}", s));
            _log.Verbose("Failed to deserialize config, creating new config");
            return new Configuration { IsNewInstall = isNewInstall };
        }
    }

    public T? GetInstance<T>() where T : class
    {
        lock (Storage)
        {
            foreach (var value in Storage.Values)
            {
                if (value is T t)
                    return t;
            }
        }
        return null;
    }

    public T? GetInstance<T>(string path) where T : class
    {
        lock (Storage)
        {
            foreach (var (key, value) in Storage)
            {
                if (key.Contains(path) && value is T t)
                    return t;
            }
        }
        return null;
    }

    public T[] GetInstances<T>() where T : class
    {
        lock (Storage)
            return Storage.Values.OfType<T>().ToArray();
    }

    public T[] GetInstances<T>(string path) where T : class
    {
        lock (Storage)
            return Storage.Where(t => t.Key.Contains(path)).Select(t => t.Value).Cast<T>().ToArray();
    }

    public object? GetInstance(string path)
    {
        lock (Storage)
            return Storage.GetValueOrDefault(path);
    }

    /// <summary>給要列舉整個儲存區的呼叫端（資料檢視視窗）：鎖內複製一份，列舉時不怕背景下載同時寫入。</summary>
    public KeyValuePair<string, object>[] Snapshot()
    {
        lock (Storage)
            return Storage.ToArray();
    }

    /// <summary>
    /// 目前語言的代碼：設定的 <see cref="Configuration.Locale"/> 是 locales.json 的第幾個；越界退回第一個。
    /// locales.json 還沒載入回 null。
    /// </summary>
    public string? CurrentLanguageCode()
    {
        var keys = GetInstance<LocaleKeys>();
        var config = GetInstance<Configuration>();
        return keys == null ? null : keys.CodeAt(config?.Locale ?? 0);
    }

    /// <summary>
    /// 同一個語言檔的查找順序：目前語言那一份在前、英文在後（缺鍵退英文）；缺的檔跳過。
    /// 結果會配置新陣列，呼叫端只在語言或語言儲存變了才重組。
    /// </summary>
    public Locale[] GetLocaleChain(string file)
    {
        var code = CurrentLanguageCode();
        var chain = new List<Locale>(2);
        lock (Storage)
        {
            if (code != null && Storage.GetValueOrDefault($"{code}/{file}") is Locale current)
                chain.Add(current);
            if (code != "en" && Storage.GetValueOrDefault($"en/{file}") is Locale en)
                chain.Add(en);
        }
        return chain.ToArray();
    }

    public string GetFilePath(Type type)
    {
        string? filePath;
        lock (Storage)
            filePath = Storage.FirstOrDefault(t => t.Value.GetType() == type).Key;
        return Path.Combine(_path, filePath);
    }

    public void Dispose()
    {
        lock (Storage)
        {
            foreach (var (_, obj) in Storage)
            {
                if (obj is IDisposable disposable)
                    disposable.Dispose();
            }
            Storage.Clear();
        }
        Deserializer = null!;
        _log = null!;
    }
}

internal class YamlStringEnumConverter : IYamlTypeConverter
{
    public bool Accepts(Type type) => type.IsEnum;

    public object ReadYaml(IParser parser, Type type)
    {
        var items = new List<string>();
        if (type.GetCustomAttributes<FlagsAttribute>().Any())
        {
            parser.TryConsume<SequenceStart>(out var sequence);
            if (sequence != null)
            {
                while (parser.TryConsume<Scalar>(out var scalar))
                {
                    items.Add(scalar.Value);
                }

                parser.TryConsume<SequenceEnd>(out _);
            }
            else
            {
                if (parser.TryConsume<Scalar>(out var scalar))
                    items.Add(scalar.Value);
            }
        }
        else if (parser.TryConsume<Scalar>(out var scalar))
            items.Add(scalar.Value);
        return Enum.Parse(type, string.Join(", ", items));
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type)
    {
        if (value == null) return;
        if (type.GetCustomAttributes<FlagsAttribute>().Any())
        {
            var str = value.ToString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            emitter.Emit(new SequenceStart(default, default, false, SequenceStyle.Any));
            foreach (var s in str)
            {
                emitter.Emit(new Scalar(s));
            }
            emitter.Emit(new SequenceEnd());
        }
        else
        {
            emitter.Emit(new Scalar(value.ToString()!));
        }
    }
}

public class StorageEventArgs : EventArgs
{
    public Type StorageType { get; set; }

    public StorageEventArgs(Type storageType)
    {
        StorageType = storageType;
    }
}