using System.Windows;
using System.Windows.Threading;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private QqNotificationStore _qqStore = null!;
    private QqBotService? _qqService;
    private readonly DispatcherTimer _qqTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _qqConfiguration = new(1, 1);
    private CancellationTokenSource? _qqSession;
    private QqNotificationSettings? _qqLiveProfile;
    private bool _qqActionBusy;
    private bool _qqDispatchBusy;
    private void InitializeQqExperience()
    {
        _qqStore = new QqNotificationStore(_diagnosticMode ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MailDigitalEmployee-qq-ui-" + Guid.NewGuid().ToString("N")) : null);
        QqPanel.ActionRequested += async (_, action) => await HandleQqActionAsync(action);
        _qqTimer.Tick += async (_, _) => await DispatchQqAsync();
        Closed += async (_, _) => { _qqTimer.Stop(); _qqSession?.Cancel(); if (_qqService is { } service) await service.DisposeAsync(); };
    }
    private async Task HandleQqActionAsync(string action)
    {
        if (_qqActionBusy) return;
        _qqActionBusy = true; QqPanel.SetBusy(true);
        try
        {
            if (action == "refresh") { await RefreshQqRecordsAsync(); return; }
            if (action is "connect" or "stop")
            {
                var configuration = action == "stop" ? _settings.Qq : QqPanel.ReadSettings();
                if (action == "stop") { configuration.Enabled = false; _qqSession?.Cancel(); }
                // Reapplying settings never turns on Microsoft's independent synchronization mode.
                _settings.Qq = configuration;
                if (!_diagnosticMode) await _settingsStore.SaveAsync(_settings);
                await ConfigureQqAsync(force: true);
            }
            else if (action == "bind")
            {
                if (_qqService is null || !_qqService.Connected) throw new InvalidOperationException("先开启 QQ 服务并保存连接，再生成绑定码。");
                QqPanel.ShowBindingCode(_qqService.CreateBindingCode());
            }
            else if (action == "unbind")
            {
                if (MessageBox.Show(this, "解除后不再向原账号发送通知，未发送的通知会取消。已发送消息不能撤回。", "解除本人 QQ 绑定", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                _settings.Qq.OwnerOpenId = "";
                if (!_diagnosticMode) await _settingsStore.SaveAsync(_settings);
                await ConfigureQqAsync(force: true);
            }
            else if (action == "test")
            {
                if (_qqService is null || !_qqService.Connected || string.IsNullOrEmpty(_settings.Qq.OwnerOpenId)) throw new InvalidOperationException("连接并绑定本人 QQ 后再测试。");
                var testId = "test:" + Guid.NewGuid().ToString("N");
                var scope = _qqService.Scope;
                await _qqService.EnqueueAsync(new(testId, "test", "邮箱助手测试通知：QQ 连接与主动发送正常。此消息不含邮件或任务内容。"), _lifetimeCts.Token);
                await DispatchQqAsync();
                var record = (await _qqStore.ReadAsync(_lifetimeCts.Token)).FirstOrDefault(x => x.Key == MailSafetyPolicy.Reference(scope + "|" + testId));
                QqPanel.ShowTestFeedback(record?.State == "Sent" ? "测试通知发送成功，请在本人 QQ 中查看。" : record?.Detail ?? "测试通知尚未确认，请查看通知记录。");
            }
            else if (action == "format-test")
            {
                if (_qqService is null || !_qqService.Connected || string.IsNullOrEmpty(_settings.Qq.OwnerOpenId)) throw new InvalidOperationException("先连接并绑定本人 QQ。");
                if (QqPanel.HasDraft) throw new InvalidOperationException("发送格式尚未保存，请先保存并连接，再发送样例。");
                var sample = new QqReportDocument { Title = "报告格式测试", Period = "仅示例数据 · 不含真实待办", Completed = 2, Pending = 3, Overdue = 1,
                    Markdown = "# 报告格式测试\n\n这是邮箱助手发送格式样例。\n\n- 已完成：2项\n- 待完成：3项\n- 逾期：1项\n\n任务标题共享未开启；此样例不含真实待办或邮件内容。", Trend = [new("今天", 2)] };
                var eventId = "format-test:" + Guid.NewGuid().ToString("N"); var scope = _qqService.Scope;
                await _qqService.EnqueueAsync(new(eventId, "format-test", "报告格式测试", sample), _lifetimeCts.Token);
                await DispatchQqAsync();
                var row = (await _qqStore.ReadAsync(_lifetimeCts.Token)).FirstOrDefault(x => x.Key == MailSafetyPolicy.Reference(scope + "|" + eventId));
                QqPanel.ShowFormatFeedback(row?.State == "Sent" ? "格式样例已获 QQ 接收确认，请在本人 QQ 查看。" : row?.Detail ?? "结果未确认，请查看通知记录。");
            }
        }
        catch (QqApiException ex) { QqPanel.SetState(false, ex.Message); }
        catch (OperationCanceledException) { QqPanel.SetState(false, "QQ 操作已取消。"); }
        catch (InvalidOperationException ex) { QqPanel.SetState(_qqService?.Connected == true, ex.Message); if (action == "format-test") QqPanel.ShowFormatFeedback(ex.Message); }
        catch { QqPanel.SetState(false, "QQ 操作未完成。请检查网络、凭据及平台事件权限后重新连接。"); }
        finally { _qqActionBusy = false; QqPanel.SetBusy(false); QqPanel.RefreshButtons(_qqService?.Connected == true); await RefreshQqRecordsAsync(); RefreshReportDeliveryStatus(); }
    }
    private async Task ConfigureQqAsync(bool force = false)
    {
        await _qqConfiguration.WaitAsync();
        try
        {
            if (!force && _qqService is { } current && _settings.Qq.Enabled && ReferenceEquals(_qqLiveProfile, _settings.Qq) && _qqSession is { IsCancellationRequested: false })
            {
                current.Safety = _settings.Safety; current.AllowWeeklyReports = _settings.Reports.WeeklyToQq;
                await _qqStore.ApplyPolicyAsync(_settings.Qq, _settings.Safety, _lifetimeCts.Token, current.AllowWeeklyReports);
                return;
            }
            _qqTimer.Stop(); _qqSession?.Cancel();
            if (_qqService is { } old) await old.DisposeAsync();
            _qqService = null; _qqSession?.Dispose(); _qqSession = null;
            var configuration = _settings.Qq;
            QqPanel.Configure(configuration);
            // Cancel pending work after opt-out, rebind or more restrictive sharing settings.
            await _qqStore.ApplyPolicyAsync(configuration, _settings.Safety, _lifetimeCts.Token, _settings.Reports.WeeklyToQq);
            if (!configuration.Enabled || _diagnosticMode)
            { QqPanel.SetState(false, _diagnosticMode ? "隔离测试：不会连接真实 QQ。" : "QQ 已停用，不连接也不外发。"); return; }
            QqBotApi.Validate(configuration);
            _qqSession = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            var session = _qqSession;
            var service = new QqBotService(configuration, _qqStore); _qqService = service; _qqLiveProfile = configuration;
            service.Safety = _settings.Safety; service.AllowWeeklyReports = _settings.Reports.WeeklyToQq;
            service.Status += text => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_qqService, service)) return;
                QqPanel.SetState(service.Connected, text); QqPanel.RefreshButtons(service.Connected);
                if (service.Connected) _qqTimer.Start();
            });
            service.SaveOwner = async (owner, token) =>
            {
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (!ReferenceEquals(_qqService, service) || !ReferenceEquals(_settings.Qq, configuration) || session.IsCancellationRequested) throw new OperationCanceledException(token);
                    await _settingsStore.BindOwnerAsync("qq", configuration.AppId, configuration.AppSecret, owner);
                    if (!ReferenceEquals(_settings.Qq, configuration) || session.IsCancellationRequested) throw new OperationCanceledException(token);
                    configuration.OwnerOpenId = owner;
                    QqPanel.Configure(configuration); QqPanel.RefreshButtons(service.Connected);
                }).Task.Unwrap();
            };
            service.Query = QueryQqAsync;
            service.TodoQuery = QueryChatTodoAsync;
            service.UseAiForChat = () => _settings.Model.IsEnabled();
            service.ChatTask = (key, message, receivedAt, token) => HandleChatTaskAsync("qq", key, message, receivedAt,
                () => ReferenceEquals(_settings.Qq, configuration) && configuration.Enabled, () => configuration.AllowChatTasks, token);
            service.ReportQuery = async (command, token) =>
            {
                token.ThrowIfCancellationRequested(); var config = _settings; var now = WorkSummaryService.Now;
                return QqReportDocument.Build(WorkSummaryService.GetPeriod(command == "周报" ? WorkReportType.Weekly : WorkReportType.Monthly, DateOnly.FromDateTime(now)), await _todoStore.ReadAsync(), now, config.Qq.IncludeFullReportTaskTitles, config.Safety);
            };
            await service.StartAsync(session.Token);
            QqPanel.SetState(service.Connected, service.Connected ? "QQ 已连接。绑定本人后可测试主动通知。" : "QQ 正在后台恢复连接，请留意状态。");
            QqPanel.RefreshButtons(service.Connected); _qqTimer.Start();
        }
        catch (OperationCanceledException) { QqPanel.SetState(false, "QQ 连接已停止。"); }
        catch (QqApiException ex) { QqPanel.SetState(false, ex.Message); }
        catch (TimeoutException) { QqPanel.SetState(false, "QQ 暂未连接，后台会退避恢复；可检查网络和事件权限，或停用服务。"); }
        catch { QqPanel.SetState(false, "QQ 连接未完成。请检查 AppID、AppSecret、单聊事件权限、网络或 IP 白名单后重新连接。"); }
        finally { _qqConfiguration.Release(); await RefreshQqRecordsAsync(); RefreshReportDeliveryStatus(); }
    }
    private async Task<string> QueryQqAsync(string command, CancellationToken ct)
    {
        // No model, shell, arbitrary URLs, credentials, email body or attachment access.
        var config = _settings;
        if (command == "告警")
        {
            var risks = await _securityAudit.ReadAsync(ct);
            return $"邮箱助手 · 安全概览\n本机记录 {risks.Count} 条风险，今日新增 {risks.Count(x => TimeZoneInfo.ConvertTime(x.FirstSeenAt, WorkSummaryService.WorkTimeZone).Date == WorkSummaryService.Now.Date)} 条。\n疑似风险已暂停自动分析，请在本机通知与安全页面核查。此消息不含邮件原文或发件人。";
        }
        var tasks = await _todoStore.ReadAsync();
        if (command == "待办") return QqSummaryBuilder.Tasks(tasks, config.Qq.IncludeTaskTitles, config.Safety);
        var now = WorkSummaryService.Now;
        return QqSummaryBuilder.Report(WorkSummaryService.GetPeriod(command == "周报" ? WorkReportType.Weekly : WorkReportType.Monthly, DateOnly.FromDateTime(now)), tasks, now, config.Qq.IncludeTaskTitles, config.Safety);
    }
    private async Task QueueQqRiskAsync(string messageId, MailSafetyFinding finding)
    {
        await QueueQuantumRiskAsync(messageId, finding);
        try
        {
            if (_qqService is not { } service || !_settings.Qq.PushSecurityAlerts) return;
            var reference = MailSafetyPolicy.Reference(messageId);
            await service.EnqueueAsync(new("risk:" + reference + ":" + finding.Code, "security",
                $"邮箱助手 · 邮件风险提醒\n发现疑似风险，已停止该邮件自动分析与创建待办。\n邮件指纹：{reference}\n请在本机收件箱与通知与安全页面核查。此提醒不含邮件原文、主题或发件人。"), _lifetimeCts.Token);
        }
        catch (OperationCanceledException) { }
        catch { QqPanel.SetState(_qqService?.Connected == true, "风险已在本机保护；QQ 提醒入队失败，请检查通知记录。"); }
    }
    private async Task QueueQqReportsAsync(IReadOnlyList<WorkReportPeriod> periods, DateTime now)
    {
        try
        {
            if (_qqService is not { } service || !_settings.Qq.PushReports) return;
            var tasks = await _todoStore.ReadAsync();
            foreach (var period in periods)
            {
                if (!ReportDeliveryPolicy.Selected(_settings.Reports, period, "qq")) continue;
                await service.EnqueueAsync(new("report:" + period.Key, "report", period.Name + "已生成", QqReportDocument.Build(period, tasks, now, _settings.Qq.IncludeFullReportTaskTitles, _settings.Safety), period.Type == WorkReportType.Weekly), _lifetimeCts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch { QqPanel.SetState(_qqService?.Connected == true, "报告已保存在本机；QQ 摘要入队失败，请检查通知记录。"); }
    }
    private async Task DispatchQqAsync()
    {
        if (_qqDispatchBusy || _qqService is not { } service || _qqSession is not { } session || !service.Connected) return;
        _qqDispatchBusy = true;
        try { service.AllowWeeklyReports = _settings.Reports.WeeklyToQq; await service.DispatchAsync(session.Token); await RefreshQqRecordsAsync(); }
        catch (OperationCanceledException) { }
        catch { QqPanel.SetState(service.Connected, "通知记录暂不可用，QQ 外发已停止；原文件未清空。"); }
        finally { _qqDispatchBusy = false; }
    }
    private async Task RefreshQqRecordsAsync()
    {
        try { var records = await _qqStore.ReadAsync(_lifetimeCts.Token); _lastQqDelivery = RecentReportStatus(records); RefreshReportDeliveryStatus(); }
        catch (OperationCanceledException) { }
        catch { QqPanel.SetState(_qqService?.Connected == true, "通知记录无法读取，已停止外发；请先备份本机数据。"); }
    }
}
