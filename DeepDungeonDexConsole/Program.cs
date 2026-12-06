using System.IO.Compression;
using System.Text;

namespace DeepDungeonDexConsole
{
    public class Program
    {
        // 非零結束會讓插件建置失敗：子模組沒初始化（空目錄）時不能悄悄打包出空的 data.dat。
        public static int Main(string[] args)
        {
            var program = new Program();
            return program.CompressDataFiles();
        }

        public int CompressDataFiles()
        {
            var runDir = AppContext.BaseDirectory;
            while (runDir.Substring(runDir.LastIndexOf(Path.DirectorySeparatorChar) + 1) != "DeepDungeonDexConsole")
            {
                runDir = runDir.Substring(0, runDir.LastIndexOf(Path.DirectorySeparatorChar));
            }
            var dataPath = Path.Combine(runDir, "data");
            var path = Path.Combine(runDir, "..", "DeepDungeonDex", "data.dat");
            if(File.Exists(path))
                File.Delete(path);
            var stream = new FileStream(path, FileMode.Create);
            var archive = new ZipArchive(stream, ZipArchiveMode.Create, true, Encoding.UTF8);
            var files = Directory.Exists(dataPath) ? Directory.GetFiles(dataPath, "*", SearchOption.AllDirectories) : Array.Empty<string>();
            var count = 0;
            var hasIndex = false;
            foreach (var file in files)
            {
                var entryName = file.Replace(dataPath, "")[1..];
                if(entryName == "crowdin.yml" || entryName.StartsWith('.'))
                    continue;
                var entry = archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                Console.WriteLine($"Compressed {file} to data.dat({entry.FullName})");
                count++;
                hasIndex |= entryName == "index.json";
            }
            archive.Dispose();
            stream.Dispose();
            if (count > 0 && hasIndex)
                return 0;
            Console.Error.WriteLine($"error: data.dat has {count} entries{(hasIndex ? "" : " and no index.json")}; is the DeepDungeonDexConsole/data submodule initialized? (git submodule update --init)");
            return 1;
        }
    }
}