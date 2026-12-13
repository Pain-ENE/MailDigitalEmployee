using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class QuantumImService : INotificationChannel, IAsyncDisposable
{
    private readonly QuantumNotificationSettings _settings;
    private readonly QuantumImApi _api;
    private readonly QuantumGateway _gateway;
    private readonly QqNotificationStore _store;
    private readonly QqNotificationDispatcher _dispatcher;
    private readonly QqBinding _binding = new();
    private readonly SemaphoreSlim _incoming = new(1, 1);
    private readonly SemaphoreSlim _sending = new(1, 1);
    private DateTimeOffset _lastReply;
    private readonly TimeSpan _sendSpacing;
    public bool Connected => _gateway.Connected;
    public string Scope => MailSafetyPolicy.Reference("quantum|" + _settings.AppId + "|" + _settings.OwnerId);
    public event Action<string>? Status;
    public event Action<string>? ReceiveStatus;
    public Func<string, CancellationToken, Task>? SaveOwner { get; set; }
    public Func<string, CancellationToken, Task<string>>? Query { get; set; }
    public Func<ChatTodoQuery, CancellationToken, Task<string>>? TodoQuery { get; set; }
    public Func<bool>? UseAiForChat { get; set; }
    public Func<string, CancellationToken, Task<QqReportDocument>>? ReportQuery { get; set; }
    public Func<string, string, DateTimeOffset, CancellationToken, Task<string>>? ChatTask { get; set; }
    public MailSafetySettings Safety { get; set; } = new();
    public bool AllowWeeklyReports { get; set; } = true;
    public NotificationCapability Capability { get; } = new("quantum", "量子密信通知", true, true,
        "C# 直连普通消息通道，无需 OpenClaw；使用 TLS，尚不提供量子加密和文件发送。");
    public QuantumImService(QuantumNotificationSettings settings, QqNotificationStore store, QuantumImApi? api = null, Func<IQuantumSocket>? socketFactory = null, TimeSpan? spacing = null)
    {
        _settings = settings; _store = store; _api = api ?? new(settings); _sendSpacing = spacing ?? TimeSpan.FromSeconds(4);
        _dispatcher = new(store, spacing, "量子密信");
        _gateway = new(_api, settings.AppId, socketFactory);
        _gateway.Status += text => Status?.Invoke(text); _gateway.MessageReceived = HandleMessageAsync;
        _gateway.ReceiveStatus += text => ReceiveStatus?.Invoke(text);
    }
    public Task StartAsync(CancellationToken ct)
    {
        if (!_settings.Enabled) throw new InvalidOperationException("先开启量子密信通知服务。");
        QuantumImApi.Validate(_settings);
        return _gateway.StartAsync(ct);
    }
    public string CreateBindingCode()
    {
        if (!Connected) throw new InvalidOperationException("先保存并连接量子密信。");
        if (_settings.OwnerId.Length > 0) throw new InvalidOperationException("已绑定本人，请先解除旧绑定。");
        return _binding.Create(DateTimeOffset.UtcNow);
    }
    public Task EnqueueAsync(NotificationMessage message, CancellationToken ct)
    {
        if (!_settings.Enabled || !_settings.AllowOrdinaryMessages || _settings.OwnerId.Length == 0
            || message.Kind == "report" && !_settings.PushReports || message.Kind == "security" && !_settings.PushSecurityAlerts) return Task.CompletedTask;
        if (message.Report is { } report && (!report.IsSafeToShare(Safety) || report.IncludesTaskTitles && !_settings.IncludeFullReportTaskTitles))
            throw new InvalidOperationException("报告不符合量子密信共享规则，未外发。");
        return _store.EnqueueAsync(Scope, message, ct, message.Report?.IncludesTaskTitles == true, QqReportFormat.Markdown);
    }
    public async Task DispatchAsync(CancellationToken ct)
    {
        await _store.ApplyPolicyAsync(_settings.QueuePolicy(), Safety, ct, AllowWeeklyReports);
        if (!Connected || !_settings.Enabled || !_settings.AllowOrdinaryMessages || _settings.OwnerId.Length == 0) return;
        await _dispatcher.DispatchRecordsAsync(Scope, (record, token) => SendContentAsync(record.Report?.Markdown ?? record.Payload, 12, token), ct);
    }
    private async Task SendContentAsync(string content, int maximumParts, CancellationToken ct)
    {
        var parts = QqReportDocument.MarkdownParts(content);
        if (parts.Count > maximumParts) throw new InvalidOperationException("报告过长，请关闭标题共享或在本机查看完整报告。");
        await _sending.WaitAsync(ct);
        try { foreach (var part in parts)
        {
            ct.ThrowIfCancellationRequested();
            if (!_settings.Enabled || !_settings.AllowOrdinaryMessages || _settings.OwnerId.Length == 0) throw new OperationCanceledException(ct);
            var remaining = _lastReply + _sendSpacing - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
            await _api.SendAsync(_settings.OwnerId, part, ct); _lastReply = DateTimeOffset.UtcNow;
        } }
        finally { _sending.Release(); }
    }
    public async Task HandleMessageAsync(QuantumIncomingMessage message, CancellationToken ct)
    {
        if (!_settings.Enabled) return;
        if (!_settings.AllowOrdinaryMessages)
        {
            ReceiveStatus?.Invoke("收到普通消息，当前设置未允许普通消息外发。");
            return;
        }
        await _incoming.WaitAsync(ct);
        try
        {
            if (_settings.OwnerId.Length == 0)
            {
                if (SaveOwner is null || !_binding.TryConsume(message.Text, DateTimeOffset.UtcNow))
                {
                    ReceiveStatus?.Invoke("收到消息，等待有效的本人绑定指令。");
                    return;
                }
                await SaveOwner(message.Owner, ct); _settings.OwnerId = message.Owner;
                Status?.Invoke("本人已绑定 · 请发送测试通知确认送达。");
                await EnqueueAsync(new("binding:" + Guid.NewGuid().ToString("N"), "test", "已绑定邮箱助手。发送“待办 / 周报 / 月报 / 告警”可查询；不执行自由指令。当前为普通消息，非量子加密。"), ct);
                return;
            }
            if (!string.Equals(message.Owner, _settings.OwnerId, StringComparison.Ordinal))
            {
                ReceiveStatus?.Invoke("收到消息，来信标识与已绑定本人不一致。");
                return;
            }
            var command = ChatTaskInbox.ReadFixedCommand(message.Text);
            var receivedAt = DateTimeOffset.UtcNow;
            var useAi = command is null && ChatTask is not null && UseAiForChat?.Invoke() == true;
            var todoQuery = command is null && !useAi && TodoQuery is not null ? ChatTodoQuery.Read(message.Text, receivedAt) : null;
            var analyzeChat = command is null && todoQuery is null;
            if (analyzeChat && (ChatTask is null || !useAi && !_settings.AllowChatTasks))
            {
                ReceiveStatus?.Invoke("收到本人消息，请单独发送：待办、周报、月报、告警或帮助。");
                return;
            }
            var key = MailSafetyPolicy.Reference(Scope + "|reply:" + message.Id); var reserved = false;
            await _store.MutateAsync(rows =>
            {
                if (rows.Any(x => x.Key == key)) return;
                rows.Add(new() { Key = key, Scope = Scope, Kind = analyzeChat ? "聊天待办回复" : "查询回复", State = "Uncertain", Attempts = 1, Detail = "正在回复，结果未确认时不自动重发" }); reserved = true;
            }, ct);
            if (!reserved) return;
            ReceiveStatus?.Invoke("已识别指令，正在生成回复。");
            try
            {
                string content;
                if (todoQuery is not null)
                    content = await TodoQuery!(todoQuery, ct);
                else if (command is null)
                    content = await ChatTask!(key, message.Text, receivedAt, ct);
                else if (command is "周报" or "月报" && ReportQuery is { } reportQuery)
                {
                    var report = await reportQuery(command, ct);
                    if (!report.IsSafeToShare(Safety) || report.IncludesTaskTitles && !_settings.IncludeFullReportTaskTitles) throw new InvalidOperationException("报告不符合共享设置。");
                    content = report.Markdown;
                }
                else content = command == "帮助" ? "邮箱助手支持：待办 / 周报 / 月报 / 告警。当前普通消息不是量子加密。" + ChatTodoQuery.Help
                    + (_settings.AllowChatTasks ? "也可发一句具体任务，待办按邮箱助手当前模式保存或同步。" : "")
                    : Query is { } query ? await query(command, ct) : "请在本机打开邮箱助手。";
                await SendContentAsync(content, 4, ct);
                await FinishReplyAsync(key, "Sent", "量子密信平台已接收查询回复", ct);
            }
            catch (NotificationApiException ex) { await FinishReplyAsync(key, "Failed", ex.Message, ct); Status?.Invoke(ex.Message); }
            catch (InvalidOperationException) { await FinishReplyAsync(key, "Failed", "报告过长或不符合共享设置，请在本机查看；未自动重发", ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { await FinishReplyAsync(key, "Uncertain", "响应未确认，不自动重发；请在客户端核对", ct); }
        }
        finally { _incoming.Release(); }
    }
    private async Task FinishReplyAsync(string key, string state, string detail, CancellationToken ct)
    {
        await _store.MutateAsync(rows => { var r = rows.Single(x => x.Key == key); r.State = state; r.Detail = detail; }, ct);
        ReceiveStatus?.Invoke(state == "Sent" ? "平台已接收回复，请在发送端查看。" : "回复状态需检查，详情见发送记录。");
    }
    public async Task<NotificationDelivery> SendAsync(NotificationMessage message, CancellationToken ct)
    {
        await EnqueueAsync(message, ct); await DispatchAsync(ct);
        var key = MailSafetyPolicy.Reference(Scope + "|" + message.EventId);
        var record = (await _store.ReadAsync(ct)).FirstOrDefault(x => x.Key == key);
        return new(record?.State == "Sent", record?.State == "Pending", record?.Detail ?? "未开启此类通知或未绑定本人");
    }
    public async ValueTask DisposeAsync() { _binding.Cancel(); await _gateway.DisposeAsync(); _api.Dispose(); }
}
