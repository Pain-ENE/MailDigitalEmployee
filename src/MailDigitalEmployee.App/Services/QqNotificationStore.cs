using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class QqNotificationRecord
{
    public string Key { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Payload { get; set; } = "";
    public string State { get; set; } = "Pending";
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset NextAttempt { get; set; } = DateTimeOffset.UtcNow;
    public string Detail { get; set; } = "等待发送";
    public bool IncludesTaskTitles { get; set; }
    public QqReportFormat Format { get; set; }
    public QqReportDocument? Report { get; set; }
    public bool IsWeeklyReport { get; set; }
}

public sealed class QqNotificationStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly byte[] Entropy = "MailDigitalEmployee.QqNotifications.v1"u8.ToArray();
    public QqNotificationStore(string? folder = null, string fileName = "qq-notifications.bin")
    {
        if (fileName is not ("qq-notifications.bin" or "quantum-notifications.bin" or "wechat-notifications.bin")) throw new ArgumentException("通知记录文件名无效。", nameof(fileName));
        _path = Path.Combine(folder ?? WorkspaceProfile.Directory, fileName);
    }
    public async Task<List<QqNotificationRecord>> ReadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct); try { return await ReadCoreAsync(ct); } finally { _gate.Release(); }
    }
    public async Task MutateAsync(Action<List<QqNotificationRecord>> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var records = await ReadCoreAsync(ct); change(records);
            if (records.Count > 10_000) throw new InvalidDataException("通知记录达到容量保护上限，请先备份并联系维护人员。");
            var bytes = await Task.Run(() => ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(records), Entropy, DataProtectionScope.CurrentUser), ct);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { await File.WriteAllBytesAsync(temporary, bytes, ct); ct.ThrowIfCancellationRequested(); File.Move(temporary, _path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _gate.Release(); }
    }
    private async Task<List<QqNotificationRecord>> ReadCoreAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return [];
        var bytes = await File.ReadAllBytesAsync(_path, ct);
        return await Task.Run(() => JsonSerializer.Deserialize<List<QqNotificationRecord>>(ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser))
            ?? throw new InvalidDataException("通知记录无法读取，已停止外发，原文件未清空。"), ct);
    }
    public Task EnqueueAsync(string scope, NotificationMessage message, CancellationToken ct, bool includesTaskTitles = false, QqReportFormat format = QqReportFormat.Text)
    {
        if (message.Summary.Length > 1800) throw new InvalidOperationException("通知摘要过长。");
        var key = MailSafetyPolicy.Reference(scope + "|" + message.EventId);
        return MutateAsync(records =>
        {
            if (!records.Any(x => x.Key == key)) records.Add(new() { Key = key, Scope = scope, Kind = message.Kind, Payload = message.Summary, IncludesTaskTitles = includesTaskTitles || message.Report?.IncludesTaskTitles == true, Report = message.Report, Format = format, IsWeeklyReport = message.IsWeeklyReport });
        }, ct);
    }
    public Task ApplyPolicyAsync(QqNotificationSettings settings, MailSafetySettings safety, CancellationToken ct, bool weeklyEnabled = true)
    {
        var scope = MailSafetyPolicy.Reference(settings.AppId + "|" + settings.OwnerOpenId);
        return MutateAsync(rows =>
        {
            foreach (var row in rows.Where(x => x.State == "Pending"))
            {
                // Pre-1.13 records did not store the weekly flag. Recognize only our generated
                // report labels so an upgrade cannot bypass the new weekly opt-out.
                if (row.Kind == "report" && !row.IsWeeklyReport &&
                    (row.Report?.Title.EndsWith(" 周报总结", StringComparison.Ordinal) == true || row.Payload.StartsWith("周报总结已生成", StringComparison.Ordinal)))
                    row.IsWeeklyReport = true;
                if (settings.Enabled && settings.OwnerOpenId.Length > 0 && row.Scope == scope
                    && (row.Kind != "report" || settings.PushReports)
                    && (!row.IsWeeklyReport || weeklyEnabled)
                    && (row.Kind != "security" || settings.PushSecurityAlerts)
                    && (row.Report is null || row.Format == settings.ReportFormat)
                    && (!row.IncludesTaskTitles || (row.Report is not null ? settings.IncludeFullReportTaskTitles && row.Report.IsSafeToShare(safety) : settings.IncludeTaskTitles && MailSafetyPolicy.Evaluate(new MailMessageSnapshot { MessageId = "queued-title", Sender = "", Subject = "", Body = row.Payload }, safety) is null))) continue;
                row.State = "Suppressed"; row.Payload = ""; row.Report = null; row.Detail = "已停用、解绑、切换格式或收紧共享，旧通知未补发";
            }
        }, ct);
    }
}

public sealed class QqNotificationDispatcher(QqNotificationStore store, TimeSpan? spacing = null, string channelName = "QQ")
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public Task DispatchAsync(string scope, Func<string, CancellationToken, Task> send, CancellationToken ct)
        => DispatchRecordsAsync(scope, (record, token) => send(record.Payload, token), ct);
    public async Task DispatchRecordsAsync(string scope, Func<QqNotificationRecord, CancellationToken, Task> send, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct)) return;
        try
        {
            var candidates = (await store.ReadAsync(ct)).Where(x => x.Scope == scope && x.State == "Pending" && x.NextAttempt <= DateTimeOffset.UtcNow).OrderBy(x => x.CreatedAt).Take(2).ToList();
            foreach (var record in candidates)
            {
                var reserved = false;
                await store.MutateAsync(rows =>
                {
                    var current = rows.Single(x => x.Key == record.Key);
                    if (current.State != "Pending") return;
                    if (current.CreatedAt < DateTimeOffset.UtcNow.AddDays(-1)) { current.State = "Expired"; current.Detail = "超过24小时，未补发旧通知"; current.Payload = ""; current.Report = null; return; }
                    if (current.Attempts >= 3) { current.State = "Failed"; current.Detail = "已达到重试上限"; current.Payload = ""; current.Report = null; return; }
                    // Persist BEFORE posting. A crash/time-out must never silently resend an uncertain message.
                    current.State = "Uncertain"; current.Attempts++; current.Detail = "发送结果尚未确认；不会自动重复发送"; reserved = true;
                }, ct);
                if (!reserved) continue;
                try
                {
                    await send(record, ct);
                    await FinishAsync(record.Key, "Sent", channelName + "平台已确认接收（不代表本人已读）", false, ct);
                }
                catch (NotificationApiException ex)
                {
                    await FinishAsync(record.Key, ex.Retryable ? "Pending" : "Failed", ex.Message, ex.Retryable, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (InvalidOperationException)
                { await FinishAsync(record.Key, "Failed", channelName == "QQ" ? "报告格式或长度不符合发送要求，请选择 .md 文件格式后重新查询" : "报告过长或不符合共享设置，请关闭标题共享或在本机查看完整报告", false, ct); }
                catch { await FinishAsync(record.Key, "Uncertain", "网络或响应异常，结果不确定；未自动重发", false, ct); }
                await Task.Delay(spacing ?? TimeSpan.FromSeconds(4), ct); // Below 20 messages/minute for the bound user.
            }
        }
        finally { _gate.Release(); }
    }
    private Task FinishAsync(string key, string state, string detail, bool retry, CancellationToken ct)
        => store.MutateAsync(rows =>
        {
            var row = rows.Single(x => x.Key == key);
            row.State = retry && row.Attempts >= 3 ? "Failed" : state;
            row.Detail = retry && row.Attempts >= 3 ? "频率限制重试达到上限，请在平台检查" : detail;
            if (row.State != "Pending") { row.Payload = ""; row.Report = null; }
            row.NextAttempt = DateTimeOffset.UtcNow.AddMinutes(row.Attempts == 1 ? 1 : 5);
        }, ct);
}
