using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

public sealed record SecurityAuditEvent(string Id, DateTimeOffset FirstSeenAt, string MailReference, string Code, string Outcome);

// No email body/subject/address, API key, URL or original exception is written here.
public sealed class SecurityAuditStore
{
    private static readonly byte[] Entropy = "MailDigitalEmployee.SecurityAudit.v1"u8.ToArray();
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public SecurityAuditStore(string? directory = null) => _path = Path.Combine(directory ?? WorkspaceProfile.Directory, "security-audit.bin");
    public async Task<IReadOnlyList<SecurityAuditEvent>> ReadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await ReadCoreAsync(ct); }
        finally { _gate.Release(); }
    }
    public async Task RecordAsync(string messageId, MailSafetyFinding finding, CancellationToken ct = default)
    {
        var reference = MailSafetyPolicy.Reference(messageId);
        var id = reference + ":" + finding.Code;
        await _gate.WaitAsync(ct);
        try
        {
            var records = await ReadCoreAsync(ct);
            if (records.Any(x => x.Id == id)) return; // Polling does not multiply alerts.
            records.Add(new(id, DateTimeOffset.UtcNow, reference, finding.Code,
                messageId.StartsWith("chat:", StringComparison.Ordinal) ? "机器人私聊 · 已拦截模型分析与待办创建" : "已阻止自动分析和创建待办；QQ 提醒状态请查看通知记录"));
            var payload = await Task.Run(() => ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(records), Entropy, DataProtectionScope.CurrentUser), ct);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { await File.WriteAllBytesAsync(temporary, payload, ct); ct.ThrowIfCancellationRequested(); File.Move(temporary, _path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _gate.Release(); }
    }
    private async Task<List<SecurityAuditEvent>> ReadCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return [];
        var encrypted = await File.ReadAllBytesAsync(_path, ct);
        // Fail closed: an unreadable audit file is never replaced by an empty log.
        return await Task.Run(() => JsonSerializer.Deserialize<List<SecurityAuditEvent>>(ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser))
            ?? throw new InvalidDataException("安全记录无法读取，已停止写入。"), ct);
    }
}
