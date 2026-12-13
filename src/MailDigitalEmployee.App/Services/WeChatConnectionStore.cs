using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

public sealed record WeChatConnection(WeChatAccount Account, DateTimeOffset BoundAt, string Cursor = "",
    string Context = "", bool Enabled = true, bool ChatTasks = false, bool WeeklyReports = false)
{
    public string[] Received { get; init; } = [];
    public string[] WeeklyAttempts { get; init; } = [];
}

public sealed class WeChatConnectionStore(string? directory = null)
{
    private readonly string _path = Path.Combine(directory ?? WorkspaceProfile.Directory, "wechat-connection.bin");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MailDigitalEmployee.WeChat.v1");

    public async Task<WeChatConnection?> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return null;
        var protectedBytes = await File.ReadAllBytesAsync(_path, ct);
        var clear = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<WeChatConnection>(clear) ?? throw new IOException("微信连接记录无法读取。");
    }

    public async Task SaveAsync(WeChatConnection? connection, CancellationToken ct)
    {
        if (connection is null) { File.Delete(_path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(connection), Entropy, DataProtectionScope.CurrentUser);
        var temp = _path + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        File.Move(temp, _path, overwrite: true);
    }
}
