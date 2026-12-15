using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;

namespace DeepDungeonDex;

public partial class Requests
{
    // 資料迴圈與語言迴圈可能同時退內嵌；ZipArchive 不是執行緒安全的，開檔與讀取都在這把鎖內。
    private readonly object _fileLock = new();
    private ZipArchive? _fileStream;
    // 條目名一律換成「/」再比：打包程式用建置機 OS 的分隔字元（Windows 是「\」）。
    private Dictionary<string, ZipArchiveEntry>? _fileEntries;

    public Task<string?> GetFromFile(string path)
    {
        try
        {
            lock (_fileLock)
            {
                if (_fileEntries == null)
                    GetDat("DeepDungeonDex.data.dat");
                if (!_fileEntries!.TryGetValue(path.Replace('\\', '/'), out var entry))
                    return Task.FromResult<string?>(null);
                using var stream = entry.Open();
                using var reader = new StreamReader(stream);
                return Task.FromResult<string?>(reader.ReadToEnd());
            }
        }
        catch (Exception e)
        {
            _log.Error(e, $"Error while trying to read: {path}");
            return Task.FromResult<string?>(null);
        }
    }

    public void GetDat(string path)
    {
        lock (_fileLock)
        {
            var compStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(path)!;
            var archive = new ZipArchive(compStream, ZipArchiveMode.Read);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
                entries.TryAdd(entry.FullName.Replace('\\', '/'), entry);
            _fileStream?.Dispose();
            _fileStream = archive;
            _fileEntries = entries;
        }
    }

    private void DisposeBundle()
    {
        lock (_fileLock)
        {
            _fileStream?.Dispose();
            _fileStream = null;
            _fileEntries = null;
        }
    }
}
