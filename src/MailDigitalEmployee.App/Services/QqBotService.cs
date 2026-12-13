using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class QqBotService : IAsyncDisposable, INotificationChannel
{
    private readonly QqNotificationSettings _settings;
    private readonly QqBotApi _api;
    private readonly QqGateway _gateway;
    private readonly QqNotificationStore _store;
    private readonly QqNotificationDispatcher _dispatcher;
    private readonly QqBinding _binding = new();
    private readonly SemaphoreSlim _messages = new(1, 1);
    private readonly HashSet<string> _seen = [];
    public event Action<string>? Status;
    public Func<string, CancellationToken, Task>? SaveOwner { get; set; }
    public Func<string, CancellationToken, Task<string>>? Query { get; set; }
    public Func<ChatTodoQuery, CancellationToken, Task<string>>? TodoQuery { get; set; }
    public Func<bool>? UseAiForChat { get; set; }
    public Func<string, CancellationToken, Task<QqReportDocument>>? ReportQuery { get; set; }
    public Func<string, string, DateTimeOffset, CancellationToken, Task<string>>? ChatTask { get; set; }
    public MailSafetySettings Safety { get; set; } = new();
    public bool AllowWeeklyReports { get; set; } = true;
    public bool Connected => _gateway.Connected;
    public NotificationCapability Capability { get; } = new("qq", "个人 QQ 机器人", true, true, "使用官方单聊接口；发送成功仍取决于平台权限、好友关系和接收开关。");
    public async Task<NotificationDelivery> SendAsync(NotificationMessage message, CancellationToken ct)
    {
        if (!_settings.Enabled || string.IsNullOrEmpty(_settings.OwnerOpenId)) return new(false, false, "QQ 未启用或未绑定本人");
        await EnqueueAsync(message, ct);
        await DispatchAsync(ct);
        var key = MailSafetyPolicy.Reference(Scope + "|" + message.EventId);
        var record = (await _store.ReadAsync(ct)).FirstOrDefault(x => x.Key == key);
        return new(record?.State == "Sent", record?.State == "Pending", record?.Detail ?? "未开启此类通知");
    }
    public QqBotService(QqNotificationSettings settings, QqNotificationStore store, QqBotApi? api = null, Func<IQqGatewaySocket>? socketFactory = null)
    {
        _settings = settings; _store = store; _api = api ?? new(settings); _dispatcher = new(store);
        _gateway = new(_api, socketFactory); _gateway.Status += text => Status?.Invoke(text);
        _gateway.MessageReceived = HandleMessageAsync;
    }
    public Task StartAsync(CancellationToken ct)
    {
        if (!_settings.Enabled) throw new InvalidOperationException("先开启 QQ 通知服务。");
        QqBotApi.Validate(_settings);
        return _gateway.StartAsync(ct);
    }
    public string CreateBindingCode()
    {
        if (!Connected) throw new InvalidOperationException("先连接机器人，再生成绑定码。");
        if (_settings.OwnerOpenId.Length > 0) throw new InvalidOperationException("已绑定本人。如需更换账号，请先解除绑定。");
        return _binding.Create(DateTimeOffset.UtcNow);
    }
    public async Task HandleMessageAsync(QqIncomingMessage message, CancellationToken ct)
    {
        if (!_settings.Enabled || message.Timestamp < DateTimeOffset.UtcNow.AddMinutes(-4) || message.Timestamp > DateTimeOffset.UtcNow.AddMinutes(1)) return;
        await _messages.WaitAsync(ct);
        try
        {
            var key = MailSafetyPolicy.Reference(message.Owner + "|" + message.Id);
            if (!_seen.Add(key)) return;
            if (_seen.Count > 2000) { _seen.Clear(); _seen.Add(key); }
            if (string.IsNullOrEmpty(_settings.OwnerOpenId))
            {
                if (SaveOwner is null || !_binding.TryConsume(message.Text, DateTimeOffset.UtcNow)) return;
                // Durable binding must succeed BEFORE any business data can leave the machine.
                await SaveOwner(message.Owner, ct); _settings.OwnerOpenId = message.Owner;
                Status?.Invoke("本人 QQ 已绑定，可以发送测试通知。");
                await _api.SendTextAsync(message.Owner, "已绑定邮箱助手。发送“待办”“周报”“月报”“告警”可查询本机摘要。", message.Id, ct);
                return;
            }
            if (!string.Equals(_settings.OwnerOpenId, message.Owner, StringComparison.Ordinal)) return;
            var command = ChatTaskInbox.ReadFixedCommand(message.Text);
            var useAi = command is null && ChatTask is not null && UseAiForChat?.Invoke() == true;
            var todoQuery = command is null && !useAi && TodoQuery is not null ? ChatTodoQuery.Read(message.Text, message.Timestamp) : null;
            var analyzeChat = command is null && todoQuery is null;
            if (analyzeChat && (ChatTask is null || !useAi && !_settings.AllowChatTasks)) return;
            // Replies use one sequence per message. A replay cannot trigger another answer after restart.
            var replyKey = MailSafetyPolicy.Reference(Scope + "|reply:" + message.Id);
            var reserved = false;
            await _store.MutateAsync(rows =>
            {
                if (rows.Any(x => x.Key == replyKey)) return;
                rows.Add(new() { Key = replyKey, Scope = Scope, Kind = analyzeChat ? "聊天待办回复" : "查询回复", State = "Uncertain", Attempts = 1, Detail = "回复结果尚未确认，不自动重发" }); reserved = true;
            }, ct);
            if (!reserved) return;
            try
            {
                if (todoQuery is not null)
                    await _api.SendTextAsync(message.Owner, await TodoQuery!(todoQuery, ct), message.Id, ct);
                else if (command is null)
                {
                    var reply = await ChatTask!(replyKey, message.Text, message.Timestamp, ct);
                    ct.ThrowIfCancellationRequested();
                    await _api.SendTextAsync(message.Owner, reply, message.Id, ct);
                }
                else
                {
                    var report = command is "周报" or "月报" && ReportQuery is { } reportQuery ? await reportQuery(command, ct) : null;
                    var text = command == "帮助" ? "邮箱助手支持：待办 / 周报 / 月报 / 告警。" + ChatTodoQuery.Help +
                        (_settings.AllowChatTasks ? "也可发一句具体任务，待办按邮箱助手当前模式保存或同步。" : "") :
                        report is null && Query is { } query ? await query(command, ct) : "请在本机打开邮箱助手后重试。";
                    if (report is not null) await QqReportSender.SendAsync(_api, message.Owner, report, _settings.ReportFormat, message.Id, ct);
                    else await _api.SendTextAsync(message.Owner, text, message.Id, ct);
                }
                await _store.MutateAsync(rows => { var row = rows.Single(x => x.Key == replyKey); row.State = "Sent"; row.Detail = "QQ 已确认接收回复"; }, ct);
            }
            catch (QqApiException ex)
            { await _store.MutateAsync(rows => { var row = rows.Single(x => x.Key == replyKey); row.State = "Failed"; row.Detail = ex.Message; }, ct); Status?.Invoke(ex.Message); }
            catch (InvalidOperationException ex)
            { await _store.MutateAsync(rows => { var row = rows.Single(x => x.Key == replyKey); row.State = "Failed"; row.Detail = "报告格式或长度需调整，请在本机查看提示"; }, ct); Status?.Invoke(ex.Message); }
        }
        finally { _messages.Release(); }
    }
    public string Scope => MailSafetyPolicy.Reference(_settings.AppId + "|" + _settings.OwnerOpenId);
    public async Task EnqueueAsync(NotificationMessage message, CancellationToken ct)
    {
        if (!_settings.Enabled || string.IsNullOrEmpty(_settings.OwnerOpenId)) return;
        if (message.Kind == "report" && !_settings.PushReports || message.Kind == "security" && !_settings.PushSecurityAlerts) return;
        if (message.Report is { IncludesTaskTitles: true } report && (!_settings.IncludeFullReportTaskTitles || !report.IsSafeToShare(Safety)))
            throw new InvalidOperationException("报告不符合当前共享规则，未加入外发队列。");
        await _store.EnqueueAsync(Scope, message, ct, message.Report is null ? message.Kind == "report" && _settings.IncludeTaskTitles : message.Report.IncludesTaskTitles, message.Report is null ? QqReportFormat.Text : _settings.ReportFormat);
    }
    public async Task DispatchAsync(CancellationToken ct)
    {
        if (!_settings.Enabled || !Connected || string.IsNullOrEmpty(_settings.OwnerOpenId)) return;
        await _store.ApplyPolicyAsync(_settings, Safety, ct, AllowWeeklyReports);
        await _dispatcher.DispatchRecordsAsync(Scope, async (record, token) =>
        {
            if (!_settings.Enabled || !Connected) throw new OperationCanceledException(token);
            if (record.Report is { } report) await QqReportSender.SendAsync(_api, _settings.OwnerOpenId, report, record.Format, null, token);
            else await _api.SendTextAsync(_settings.OwnerOpenId, record.Payload, null, token);
        }, ct);
    }
    public async ValueTask DisposeAsync() { _binding.Cancel(); await _gateway.DisposeAsync(); _api.Dispose(); }
}
