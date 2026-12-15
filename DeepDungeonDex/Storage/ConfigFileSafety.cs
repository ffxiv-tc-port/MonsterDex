using System;
using System.Collections.Generic;
using System.IO;

namespace DeepDungeonDex.Storage;

// 本檔契約（艦隊範本 config-load-safety）：讀壞的原檔在被覆寫之前先複製成 <檔名>.bad-<時間>；
// 既有備份永不覆寫（CreateNew）；同內容只留一份（設定只在設定視窗儲存時寫，不改設定時每次載入都讀到同一份壞檔）。
// BackupUnreadable 永不擲例外。
internal static class ConfigFileSafety
{
    // 備份失敗、還欠一份的原檔（值＝當時的 log）；寫回前由 RequireBackup 補。
    private static readonly Dictionary<string, Action<string>> Owed = new(StringComparer.OrdinalIgnoreCase);

    // 寫回前呼叫：欠備份的原檔先補一份，補不成就擲例外 ⇒ 呼叫端的存檔 catch 記錄，原檔不動。
    public static void RequireBackup(string path)
    {
        Action<string>? log;
        lock (Owed)
        {
            if (!Owed.TryGetValue(path, out log))
                return;
        }

        var line = "";
        if (File.Exists(path) && BackupUnreadable(path, "先前沒有完整讀進來", m => line = m) == null)
            throw new IOException(line);
        lock (Owed)
            Owed.Remove(path);
        if (line.Length > 0)
            log(line);
    }

    // 回傳這份內容的備份檔名（含「早已備份過」的那一份）；失敗回 null。
    public static string? BackupUnreadable(string path, string reason, Action<string> log, Func<DateTime>? now = null)
    {
        var name = Path.GetFileName(path);
        try
        {
            var original = File.ReadAllBytes(path);
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            foreach (var old in new DirectoryInfo(dir).EnumerateFiles(name + ".bad-*"))
            {
                if (old.Length == original.Length && File.ReadAllBytes(old.FullName).AsSpan().SequenceEqual(original))
                {
                    log($"[設定] {name}：{reason}；相同內容已備份過（{old.Name}），這次不再另存。之後在設定視窗儲存時會用目前的值整份覆寫 {name}。");
                    return old.Name;
                }
            }

            var backup = Path.Combine(dir, $"{name}.bad-{(now ?? (() => DateTime.Now))():yyyyMMdd-HHmmss-fff}");
            using (var fs = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                fs.Write(original);
            log($"[設定] {name}：{reason}；原檔已備份為 {Path.GetFileName(backup)}。之後在設定視窗儲存時會用目前的值整份覆寫 {name}。");
            return Path.GetFileName(backup);
        }
        catch (Exception e)
        {
            log($"[設定] {name}：{reason}；備份原檔失敗（{e.GetType().Name}: {e.Message}）。存檔前會再試一次，備份不成就不覆寫 {name}。");
            lock (Owed)
                Owed.TryAdd(path, log);
            return null;
        }
    }
}
