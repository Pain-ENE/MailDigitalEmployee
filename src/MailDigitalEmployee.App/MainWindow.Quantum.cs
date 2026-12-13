using System.Windows;
using System.Windows.Threading;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private QqNotificationStore _quantumStore = null!;
    private QuantumImService? _quantumService;
    private CancellationTokenSource? _quantumSession;
    private QuantumNotificationSettings? _quantumLiveProfile;
    private readonly SemaphoreSlim _quantumConfiguration = new(1, 1);
    private readonly DispatcherTimer _quantumTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _quantumActionBusy, _quantumDispatchBusy;
    private string _lastQqDelivery = "", _lastQuantumDelivery = "";
    private void InitializeQuantumExperience()
    {
        _quantumStore = new(_diagnosticMode ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MailDigitalEmployee-quantum-ui-" + Guid.NewGuid().ToString("N")) : null, "quantum-notifications.bin");
        QuantumPanel.ActionRequested += async (_, action) => await HandleQuantumActionAsync(action);
        _quantumTimer.Tick += async (_, _) => await DispatchQuantumAsync();
        Closed += async (_, _) => { _quantumTimer.Stop(); _quantumSession?.Cancel(); if (_quantumService is { } service) await service.DisposeAsync(); };
        WeeklyQqBox.Checked += (_, _) => RefreshReportDeliveryStatus(); WeeklyQqBox.Unchecked += (_, _) => RefreshReportDeliveryStatus();
        WeeklyQuantumBox.Checked += (_, _) => RefreshReportDeliveryStatus(); WeeklyQuantumBox.Unchecked += (_, _) => RefreshReportDeliveryStatus();
    }
    private void RefreshReportDeliveryStatus()
    {
        if (QqDeliveryStatus is null || QuantumDeliveryStatus is null) return;
        WeChatDeliveryStatus.Text = WeChatReportReadiness();
        var qqSelected = WeeklyQqBox.IsChecked == true; var quantumSelected = WeeklyQuantumBox.IsChecked == true;
        QqDeliveryStatus.Text = (qqSelected != _settings.Reports.WeeklyToQq ? "更改待保存 · 将" + (qqSelected ? "启用" : "停用") + "周报发送" : ReportDeliveryPolicy.QqReadiness(_settings, _qqService?.Connected == true)) + _lastQqDelivery;
        QuantumDeliveryStatus.Text = (quantumSelected != _settings.Reports.WeeklyToQuantum ? "更改待保存 · 将" + (quantumSelected ? "启用" : "停用") + "周报发送" : ReportDeliveryPolicy.QuantumReadiness(_settings, _quantumService?.Connected == true)) + _lastQuantumDelivery;
    }
    private static string RecentReportStatus(IEnumerable<QqNotificationRecord> rows)
    {
        var row = rows.Where(x => x.Kind == "report").OrderByDescending(x => x.CreatedAt).FirstOrDefault();
        if (row is null) return " · 暂无报告记录";
        var state = row.State switch { "Sent" => "平台已接收", "Pending" => "等待发送", "Uncertain" => "结果待确认，不重发", "Failed" => "发送已停止", "Suppressed" => "已取消", _ => "未送达" };
        return $"\n最近报告 {TimeZoneInfo.ConvertTime(row.CreatedAt, WorkSummaryService.WorkTimeZone):MM-dd HH:mm} · {state}";
    }
    private async Task HandleQuantumActionAsync(string action)
    {
        if (_quantumActionBusy) return;
        _quantumActionBusy = true; QuantumPanel.SetBusy(true);
        if (action == "connect") QuantumPanel.ShowConnectionProgress("正在保存配置，随后验证凭据并建立连接…");
        try
        {
            if (action == "refresh") { await RefreshQuantumRecordsAsync(); return; }
            if (action is "connect" or "stop")
            {
                // Stop is immediate and does not depend on validity of unrelated unsaved fields.
                var configuration = action == "stop" ? _settings.Quantum : QuantumPanel.ReadSettings();
                if (action == "stop") { configuration.Enabled = false; _quantumSession?.Cancel(); }
                _settings.Quantum = configuration;
                if (!_diagnosticMode) await _settingsStore.SaveAsync(_settings);
                await ConfigureQuantumAsync(force: true);
                _lastSummaryCheck = DateTime.MinValue;
            }
            else if (action == "bind")
            {
                if (_quantumService is null || !_settings.Quantum.AllowOrdinaryMessages) throw new InvalidOperationException("先保存连接，并明确允许普通消息外发。");
                QuantumPanel.ShowBindingCode(_quantumService.CreateBindingCode());
            }
            else if (action == "unbind")
            {
                if (MessageBox.Show(this, "解除后停止向原账号发送，待发送通知会取消。已发送内容不能撤回。", "解除量子密信本人绑定", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                _settings.Quantum.OwnerId = "";
                if (!_diagnosticMode) await _settingsStore.SaveAsync(_settings);
                await ConfigureQuantumAsync(force: true);
            }
            else if (action == "test")
            {
                if (QuantumPanel.HasDraft) throw new InvalidOperationException("先保存更改，再发送测试通知。");
                if (_quantumService is not { Connected: true } service || _settings.Quantum.OwnerId.Length == 0) throw new InvalidOperationException("先连接并绑定本人。");
                var delivery = await service.SendAsync(new("test:" + Guid.NewGuid().ToString("N"), "test", "邮箱助手测试通知：量子密信普通消息通道测试。本消息不含工作数据，不是量子加密消息。"), _lifetimeCts.Token);
                QuantumPanel.ShowFeedback(delivery.Sent ? "平台已确认接收，请在本人量子密信客户端核对消息。" : delivery.Status);
            }
        }
        catch (OperationCanceledException) { QuantumPanel.SetState(false, "量子密信操作已停止。"); }
        catch (NotificationApiException ex) { QuantumPanel.SetState(_quantumService?.Connected == true, ex.Message); }
        catch (InvalidOperationException ex) { QuantumPanel.SetState(_quantumService?.Connected == true, ex.Message); }
        catch { QuantumPanel.SetState(false, "量子密信操作未完成，请检查凭据、权限和网络。不会自动重发未确认消息。"); }
        finally
        {
            _quantumActionBusy = false; QuantumPanel.SetBusy(false);
            await RefreshQuantumRecordsAsync(); RefreshReportDeliveryStatus();
        }
    }
    private async Task ConfigureQuantumAsync(bool force = false)
    {
        await _quantumConfiguration.WaitAsync();
        try
        {
            if (!force && _quantumService is { } current && _settings.Quantum.Enabled && ReferenceEquals(_quantumLiveProfile, _settings.Quantum) && _quantumSession is { IsCancellationRequested: false })
            {
                current.Safety = _settings.Safety; current.AllowWeeklyReports = _settings.Reports.WeeklyToQuantum;
                await _quantumStore.ApplyPolicyAsync(_settings.Quantum.QueuePolicy(), _settings.Safety, _lifetimeCts.Token, current.AllowWeeklyReports);
                return;
            }
            _quantumTimer.Stop(); _quantumSession?.Cancel();
            if (_quantumService is { } old) await old.DisposeAsync();
            _quantumService = null; _quantumSession?.Dispose(); _quantumSession = null;
            var configuration = _settings.Quantum;
            QuantumPanel.Configure(configuration);
            QuantumPanel.SetReceiveStatus();
            if (configuration.Enabled && !_diagnosticMode) QuantumPanel.SetState(false, "配置已保存，正在验证凭据并连接量子密信…");
            await _quantumStore.ApplyPolicyAsync(configuration.QueuePolicy(), _settings.Safety, _lifetimeCts.Token, _settings.Reports.WeeklyToQuantum);
            if (!configuration.Enabled || _diagnosticMode)
            { QuantumPanel.SetState(false, _diagnosticMode ? "隔离测试 · 未连接真实量子密信" : "已停用，不连接也不外发。"); return; }
            QuantumImApi.Validate(configuration);
            _quantumSession = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            var session = _quantumSession;
            var service = new QuantumImService(configuration, _quantumStore) { Safety = _settings.Safety, AllowWeeklyReports = _settings.Reports.WeeklyToQuantum }; _quantumService = service; _quantumLiveProfile = configuration;
            service.Status += text => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_quantumService, service)) return;
                QuantumPanel.SetState(service.Connected, text); RefreshReportDeliveryStatus();
                if (service.Connected) _quantumTimer.Start();
            });
            service.ReceiveStatus += text => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_quantumService, service)) QuantumPanel.SetReceiveStatus(text);
            });
            service.SaveOwner = async (owner, ct) =>
            {
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (!ReferenceEquals(_quantumService, service) || !ReferenceEquals(_settings.Quantum, configuration) || session.IsCancellationRequested) throw new OperationCanceledException(ct);
                    await _settingsStore.BindOwnerAsync("quantum", configuration.AppId, configuration.AppSecret, owner);
                    if (!ReferenceEquals(_settings.Quantum, configuration) || session.IsCancellationRequested) throw new OperationCanceledException(ct);
                    configuration.OwnerId = owner;
                    QuantumPanel.Configure(configuration); QuantumPanel.SetState(service.Connected, "本人已绑定，请发送测试通知。"); RefreshReportDeliveryStatus();
                }).Task.Unwrap();
            };
            service.Query = async (command, ct) =>
            {
                if (command == "告警") return $"邮箱助手 · 安全记录 {(await _securityAudit.ReadAsync(ct)).Count} 条。请在本机核查，未包含邮件原文或发件人。";
                return QqSummaryBuilder.Tasks(await _todoStore.ReadAsync(), false, _settings.Safety);
            };
            service.ChatTask = (key, message, receivedAt, token) => HandleChatTaskAsync("quantum", key, message, receivedAt,
                () => ReferenceEquals(_settings.Quantum, configuration) && configuration.Enabled && configuration.AllowOrdinaryMessages, () => configuration.AllowChatTasks, token);
            service.TodoQuery = QueryChatTodoAsync;
            service.UseAiForChat = () => _settings.Model.IsEnabled();
            service.ReportQuery = async (command, ct) =>
            {
                ct.ThrowIfCancellationRequested(); var now = WorkSummaryService.Now;
                return QqReportDocument.Build(WorkSummaryService.GetPeriod(command == "周报" ? WorkReportType.Weekly : WorkReportType.Monthly, DateOnly.FromDateTime(now)), await _todoStore.ReadAsync(), now, configuration.IncludeFullReportTaskTitles, _settings.Safety);
            };
            await service.StartAsync(session.Token);
            if (!service.Connected) throw new InvalidOperationException("连接刚建立即已断开，请核对平台事件权限后重试。");
            _quantumTimer.Start();
            QuantumPanel.SetState(service.Connected, configuration.AllowOrdinaryMessages ? "已连接 · 普通消息，非量子加密；绑定本人后可测试。" : "已连接，外发暂停。请确认允许普通消息后保存。");
        }
        catch (OperationCanceledException) { QuantumPanel.SetState(false, "连接已停止。"); }
        catch (NotificationApiException ex) { QuantumPanel.SetState(false, ex.Message); }
        catch (TimeoutException) { QuantumPanel.SetState(false, "连接暂未建立（25秒），后台会退避重试；配置已保留，可检查网络或停用服务。"); }
        catch (InvalidOperationException ex) { QuantumPanel.SetState(false, ex.Message); }
        catch { QuantumPanel.SetState(false, "量子密信未连接，请检查智能助理凭据、事件权限与网络。"); }
        finally { _quantumConfiguration.Release(); await RefreshQuantumRecordsAsync(); RefreshReportDeliveryStatus(); }
    }
    private async Task QueueQuantumReportsAsync(IReadOnlyList<WorkReportPeriod> periods, DateTime now)
    {
        try
        {
            if (_quantumService is not { } service || !_settings.Quantum.PushReports) return;
            var tasks = await _todoStore.ReadAsync();
            foreach (var period in periods)
            {
                if (!ReportDeliveryPolicy.Selected(_settings.Reports, period, "quantum")) continue;
                await service.EnqueueAsync(new("report:" + period.Key, "report", period.Name + "已生成",
                    QqReportDocument.Build(period, tasks, now, _settings.Quantum.IncludeFullReportTaskTitles, _settings.Safety), period.Type == WorkReportType.Weekly), _lifetimeCts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch { QuantumPanel.SetState(_quantumService?.Connected == true, "报告已在本机保存，量子密信入队失败，请检查记录。"); }
    }
    private async Task QueueQuantumRiskAsync(string messageId, MailSafetyFinding finding)
    {
        try
        {
            if (_quantumService is not { } service || !_settings.Quantum.PushSecurityAlerts) return;
            var reference = MailSafetyPolicy.Reference(messageId);
            await service.EnqueueAsync(new("risk:" + reference + ":" + finding.Code, "security", "邮箱助手 · 疑似邮件风险已拦截，未自动分析或创建任务。\n指纹：" + reference + "\n请在本机核查。未包含邮件正文、主题或发件人。"), _lifetimeCts.Token);
        }
        catch (OperationCanceledException) { }
        catch { QuantumPanel.SetState(_quantumService?.Connected == true, "本机已保护，量子密信提醒未入队。"); }
    }
    private async Task DispatchQuantumAsync()
    {
        if (_quantumDispatchBusy || _quantumService is not { Connected: true } service || _quantumSession is not { } session) return;
        _quantumDispatchBusy = true;
        try { service.AllowWeeklyReports = _settings.Reports.WeeklyToQuantum; await service.DispatchAsync(session.Token); await RefreshQuantumRecordsAsync(); }
        catch (OperationCanceledException) { }
        catch { QuantumPanel.SetState(service.Connected, "通知记录暂不可用，外发已暂停；原文件未清空。"); }
        finally { _quantumDispatchBusy = false; }
    }
    private async Task RefreshQuantumRecordsAsync()
    {
        try
        {
            var records = await _quantumStore.ReadAsync(_lifetimeCts.Token);
            _lastQuantumDelivery = RecentReportStatus(records); RefreshReportDeliveryStatus();
        }
        catch (OperationCanceledException) { }
        catch { QuantumPanel.SetState(_quantumService?.Connected == true, "通知记录不可读，请备份检查；外发已停止。"); }
    }
}
