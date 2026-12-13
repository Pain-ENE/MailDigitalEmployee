using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

// Only application history participates. Credentials, device bindings and cloud state never enter the archive.
internal sealed class HistoryArchive(string root)
{
    private static readonly string[] Stores = ["history.bin", "tasks.bin", "processed.json", "analysis-cache.bin",
        "security-audit.bin", "token-usage.json", "qq-notifications.bin", "quantum-notifications.bin", "wechat-notifications.bin"];
    private static readonly byte[] Entropy = "MailDigitalEmployee.HistoryArchive.v1"u8.ToArray();
    private const long Limit = 256L * 1024 * 1024;
    private readonly string _root = Path.GetFullPath(root);
    internal string Folder => Path.Combine(_root, "Backups");
    private string Pause => Path.Combine(_root, "connections.paused");
    private string Journal => Path.Combine(_root, "history.transaction");
    internal bool Paused => File.Exists(Pause);
    internal bool Interrupted => File.Exists(Journal);
    private static void Check(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("不支持链接目录或文件。");
    }
    internal string[] List()
    {
        if (!Directory.Exists(Folder)) return [];
        Check(Folder);
        return Directory.EnumerateFiles(Folder, "*.mde").Select(x => Path.GetFileName(x))
            .Where(ValidName).OrderDescending(StringComparer.Ordinal).ToArray();
    }
    private static bool ValidName(string name) => System.Text.RegularExpressions.Regex.IsMatch(name,
        @"\A[0-9]{8}-[0-9]{6}-[0-9a-f]{8}\.mde\z");

    private string Resolve(string key)
    {
        if (Stores.Contains(key) || Stores.Any(s => key == s + ".tmp")) return Path.Combine(_root, key);
        if (!key.StartsWith("Reports/", StringComparison.Ordinal)) throw new InvalidDataException();
        var leaf = key[8..];
        if (leaf.Length == 0 || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Path.GetExtension(leaf) is not (".md" or ".html")) throw new InvalidDataException();
        var reports = Path.Combine(_root, "Reports");
        if (Directory.Exists(reports)) Check(reports);
        return Path.Combine(reports, leaf);
    }

    private Dictionary<string, byte[]> Snapshot()
    {
        Check(_root);
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        void Add(string key, string? hash = null)
        {
            var path = Resolve(key);
            if (!File.Exists(path)) return;
            Check(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if ((total += stream.Length) > Limit) throw new IOException("备份超过 256 MB，未执行清空。");
            var data = new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);
            if (hash == null || Convert.ToHexString(SHA256.HashData(data)) == hash) files[key] = data;
        }
        foreach (var file in Stores) { Add(file); Add(file + ".tmp"); }
        // Never remove external paths, unrelated documents or hand-edited exports.
        foreach (var task in new LocalTodoStore(_root).ReadAsync().GetAwaiter().GetResult().Where(x => x.ReportKey != null))
        {
            foreach (var (path, hash) in new[] { (task.ReportFilePath, task.ReportFileHash), (task.ReportHtmlPath, task.ReportHtmlHash) })
                if (path != null && hash != null && Path.GetDirectoryName(path)?.Equals(Path.Combine(_root,"Reports"), StringComparison.OrdinalIgnoreCase) == true)
                    Add("Reports/" + Path.GetFileName(path), hash);
        }
        return files;
    }

    private Dictionary<string,byte[]> Read(string name)
    {
        if (!ValidName(name)) throw new InvalidDataException();
        Check(Folder);
        var file = Path.Combine(Folder,name);
        Check(file);
        if (new FileInfo(file).Length > Limit * 2) throw new InvalidDataException();
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
        var rows = JsonSerializer.Deserialize<Dictionary<string,byte[]>>(bytes) ?? throw new InvalidDataException();
        foreach (var key in rows.Keys) _ = Resolve(key);
        return new(rows, StringComparer.OrdinalIgnoreCase);
    }
    private string Save(Dictionary<string, byte[]> rows)
    {
        Directory.CreateDirectory(Folder);
        Check(Folder);
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8] + ".mde";
        var path = Path.Combine(Folder,name);
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(rows), Entropy, DataProtectionScope.CurrentUser);
        var pending = path + ".partial";
        using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(pending,path);
        var verified = Read(name);
        if (rows.Count != verified.Count || rows.Any(x => !verified[x.Key].AsSpan().SequenceEqual(x.Value))) throw new InvalidDataException();
        return name;
    }
    internal string Backup()
    {
        Directory.CreateDirectory(_root);
        var files = Snapshot();
        foreach (var file in Stores)
        {
            var path = Resolve(file);
            if (File.Exists(path) != files.ContainsKey(file) ||
                (files.TryGetValue(file, out var content) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(content)))
                throw new IOException("数据正在更新，请稍后重试。");
        }
        return Save(files);
    }

    // Called only during exclusive startup after password verification, before any service is constructed.
    internal void Apply(string action, string? name)
    {
        if (Interrupted) Recover();
        Check(_root);
        if (action == "resume" && Paused) { File.Delete(Pause); return; }
        if (action != "clear" && action != "restore") throw new InvalidOperationException();
        var replacement = action == "restore" ? Read(name ?? "") : new Dictionary<string,byte[]>();
        var existing = Snapshot();
        var rollback = Save(existing);
        foreach (var key in replacement.Keys)
            if (File.Exists(Resolve(key)) && !existing.ContainsKey(key)) throw new IOException("已有同名文件，无法安全覆盖。");
        var prior = Paused;
        var journal = new Transaction(rollback, prior, replacement.Keys.ToArray());
        var temp = Journal + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(journal), Entropy, DataProtectionScope.CurrentUser));
        File.Move(temp, Journal);
        try
        {
            foreach (var key in existing.Keys) File.Delete(Resolve(key));
            WriteFiles(replacement);
            SetPaused(action == "clear");
            File.Delete(Journal);
        }
        catch { Recover(); throw; }
    }
    private sealed record Transaction(string Backup, bool Paused, string[] Incoming);
    internal void Recover()
    {
        if (!Interrupted) return;
        Check(Journal);
        var txn = JsonSerializer.Deserialize<Transaction>(ProtectedData.Unprotect(File.ReadAllBytes(Journal), Entropy, DataProtectionScope.CurrentUser))
            ?? throw new InvalidDataException();
        var original = Read(txn.Backup);
        foreach (var key in txn.Incoming)
            if (!original.ContainsKey(key)) File.Delete(Resolve(key));
        WriteFiles(original);
        SetPaused(txn.Paused);
        File.Delete(Journal);
    }
    private void SetPaused(bool paused)
    {
        if (!paused) File.Delete(Pause);
        else if (!Paused) using (File.Create(Pause)) { }
    }
    private void WriteFiles(Dictionary<string,byte[]> files)
    {
        foreach (var (key,data) in files)
        {
            var path = Resolve(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) continue;
            var tmp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var s = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { s.Write(data); s.Flush(true); }
                File.Move(tmp,path,true);
            }
            finally { File.Delete(tmp); }
        }
    }
}
