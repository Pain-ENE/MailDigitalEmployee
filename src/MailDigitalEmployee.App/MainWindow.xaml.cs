using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow : Window
{
    private readonly SecureSettingsStore _settingsStore = new();
    private readonly ProcessingStateStore _stateStore;
    private readonly ActionHistoryStore _historyStore;
    private readonly AnalysisCacheStore _analysisCache;
    private readonly SecurityAuditStore _securityAudit;
    private readonly ObservableCollection<ActionItem> _items = [];
    private readonly ObservableCollection<string> _filterRules = [];
    private readonly DispatcherTimer _pollTimer = new();
    private readonly DispatcherTimer _todoStatusTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _summaryTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _dashboardTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _showingDashboard;
    private bool _showingWorkDashboard;
    private readonly DispatcherTimer _policyTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly bool _diagnosticMode;
    private bool _summaryInProgress;
    private DateTime _lastSummaryCheck = DateTime.MinValue;
    private readonly MarkdownReportService _workReports;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private AppSettings _settings = AppSettings.CreateDefault();
    private MailboxView _activeView = MailboxView.Inbox;
    private bool _refreshInProgress;
    private bool _busy;
    private bool _showingFilterRules;
    private bool _todoStatusSyncInProgress;
    private bool _todoAuthorized;
    private DateTimeOffset _lastTodoStatusCheck = DateTimeOffset.MinValue;
    private readonly Func<IRemoteTodoGateway>? _diagnosticTodoGateway;
    private bool _applyingMailSettings;

    private enum MailboxView { Inbox, Synced, Filtered, Ignored }

    public MainWindow() : this(false) { }

    public MainWindow(bool diagnosticMode, Func<IRemoteTodoGateway>? diagnosticTodoGateway = null)
    {
        if (!diagnosticMode && diagnosticTodoGateway is not null) throw new ArgumentException("模拟同步仅用于隔离诊断。", nameof(diagnosticTodoGateway));
        _diagnosticMode = diagnosticMode;
        _diagnosticTodoGateway = diagnosticTodoGateway;
        var mailStoreFolder = diagnosticMode ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MailDigitalEmployee-mail-ui-" + Guid.NewGuid().ToString("N")) : null;
        _archive = new HistoryArchive(mailStoreFolder ?? WorkspaceProfile.NormalDirectory);
        _inPresentation = !diagnosticMode && _archive.Paused;
        _trialArchive = new HistoryArchive(System.IO.Path.Combine(mailStoreFolder ?? WorkspaceProfile.NormalDirectory, "Presentation"));
        _stateStore = new(mailStoreFolder);
        _historyStore = new(mailStoreFolder);
        _analysisCache=new AnalysisCacheStore(diagnosticMode?System.IO.Path.Combine(System.IO.Path.GetTempPath(),"MailDigitalEmployee-analysis-ui-"+Guid.NewGuid().ToString("N")):null);
        _securityAudit = new SecurityAuditStore(diagnosticMode ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MailDigitalEmployee-security-ui-" + Guid.NewGuid().ToString("N")) : null);
        _todoStore=new LocalTodoStore(diagnosticMode?System.IO.Path.Combine(System.IO.Path.GetTempPath(),"MailDigitalEmployee-ui-"+Guid.NewGuid().ToString("N")):null);
        _localSync=new LocalTodoSync(_todoStore);
        _workReports=new MarkdownReportService(_todoStore,diagnosticMode?System.IO.Path.Combine(System.IO.Path.GetTempPath(),"MailDigitalEmployee-reports-ui-"+Guid.NewGuid().ToString("N")):null);
        InitializeComponent();
        InitializeDesktopExperience();
        InitializeTaskExperience();
        InitializeQqExperience();
        InitializeQuantumExperience();
        if (diagnosticMode) _weChatStore = new(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MailDigitalEmployee-wechat-options-" + Guid.NewGuid().ToString("N")));
        _weChatRecordStore = new(diagnosticMode ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MailDigitalEmployee-wechat-ui-" + Guid.NewGuid().ToString("N")) : null, "wechat-notifications.bin");
        InitializeChatTaskExperience();
        InitializeWeChatExperience();
        InitializeAppearance();
        InitializeWorkspaceLock();
        WorkDashboard.OpenTaskRequested += (_, item) => { if(item.MessageId.StartsWith("task:")){TasksView_Click(this,new RoutedEventArgs());TaskCenter.SelectTask(item.MessageId[5..]);}else{ApplyView(MailboxView.Inbox); MailList.SelectedItem = item; MailList.ScrollIntoView(item);} };
        _policyTimer.Tick += (_, _) => CollapsePolicy();
        WorkDashboard.RefreshRequested += async (_, _) =>
        {
            await RunBusyAsync("正在更新 To Do 状态…", async () =>
            {
                var changed = await SyncTodoStatusesCoreAsync(allowInteractive: false);
                WorkDashboard.Refresh(DashboardItems());
                WorkDashboard.WorkMessage.Text = $"状态已更新，本次变化 {changed} 项。";
            });
        };
        Dashboard.BudgetSaved += async (_, budget) => await SaveTokenBudgetAsync(budget);
        Dashboard.RetryRequested += async (_, _) =>
        {
            if (_refreshInProgress || _busy) { Dashboard.DashboardMessage.Text = "请等待当前任务完成。"; return; }
            try
            {
                var count = await _analysisCache.AllowFailedRetryAsync();
                Dashboard.DashboardMessage.Text = $"已允许 {count} 封失败邮件重试一次。";
                if (count > 0) await RefreshInboxAsync(automatic: false);
                await Dashboard.RefreshAsync(_settings, _items.ToList(), _diagnosticMode);
            }
            catch (Exception ex) { Dashboard.DashboardMessage.Text = ex.Message; }
        };
        _dashboardTimer.Tick += async (_, _) =>
        {
            if (_showingDashboard) await Dashboard.RefreshAsync(_settings, _items.ToList(), _diagnosticMode, updateForm: false);
            if (_showingWorkDashboard) WorkDashboard.Refresh(DashboardItems());
        };
        MailList.ItemsSource = _items;
        FilterRulesList.ItemsSource = _filterRules;
        _pollTimer.Tick += async (_, _) => await RefreshInboxAsync(automatic: true);
        _todoStatusTimer.Tick += async (_, _) => await RefreshTodoStatusesAutomaticallyAsync();
        Activated += async (_, _) => { if (!_diagnosticMode) await RefreshTodoStatusesAutomaticallyAsync(); };
        _summaryTimer.Tick += async (_, _) => await GenerateWorkReportsAsync();
        Loaded += async (_, _) =>
        {
            if (diagnosticMode)
            {
                ApplySettingsToForm();
                SeedWelcomeItems();
                ApplyView(MailboxView.Inbox);
                return;
            }
            _settings = await _settingsStore.LoadAsync();
            foreach (var item in (await _historyStore.LoadAsync()).Where(item => !WorkspaceProfile.IsDemonstration || item.IsTest))
            {
                item.Body = ChineseTextRepair.Repair(item.Body); item.Subject = ChineseTextRepair.Repair(item.Subject);
                item.Sender = ChineseTextRepair.Repair(item.Sender); item.Summary = ChineseTextRepair.Repair(item.Summary);
                _items.Add(item);
            }
            ApplySettingsToForm();
            try { await _todoStore.MigrateAsync(_items);await ReloadTasksAsync();UpdateTaskMode(); }
            catch(Exception ex)
            {
                StatusBarText.Text="待办记录读取失败，已暂停自动处理，原文件未清空："+ex.Message;
                if (!_workspaceLocked) MessageBox.Show(this,"待办记录无法读取。为保护已有数据，自动处理已暂停。请备份本地记录并检查日志后重新启动。","待办数据保护",MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            try { if (!_inPresentation) WindowsStartupService.Apply(_settings.StartWithWindows); }
            catch (Exception ex) { StatusBarText.Text = $"开机启动设置失败：{ex.Message}"; }
            if (Environment.GetCommandLineArgs().Contains("--autostart")) WindowState = WindowState.Minimized;
            await RestoreTodoAuthorizationStateAsync();
            UpdatePolicySummary();
            SeedWelcomeItems();
            WorkDashboardView_Click(this,new RoutedEventArgs());
            ConfigurePolling();
            _summaryTimer.Start();
            _dashboardTimer.Start();
            _chatReminderTimer.Start();
            _ = ConfigureQqAsync();
            _ = ConfigureQuantumAsync();
            _ = RestoreWeChatAsync();
            if (_settings.TestConnectionsOnStartup) await TestSavedConnectionsAsync();
            await GenerateWorkReportsAsync();
            if (_pollTimer.IsEnabled) await RefreshInboxAsync(automatic: true);
        };
        Closed += (_, _) => { _pollTimer.Stop(); _todoStatusTimer.Stop(); _summaryTimer.Stop(); _dashboardTimer.Stop(); _policyTimer.Stop(); _lifetimeCts.Cancel(); };
    }

    private void SeedWelcomeItems()
    {
        if (_items.Count > 0) return;
        _items.Add(new ActionItem
        {
            MessageId = "demo-1", Sender = "使用提示", Subject = "连接邮箱，开始整理待办",
            ReceivedAt = DateTimeOffset.Now, Summary = "在设置中连接邮箱，然后刷新收件箱。模型和外部同步可以稍后设置。",
            SuggestedTitle = "完成邮箱助手连接配置", Confidence = 100,
            Reason = "这是本地引导任务，不会同步到 Microsoft To Do。",
            Body = "连接邮箱后可在邮箱助手中阅读邮件并手动创建本机待办。需要自动识别时，再启用模型。",
            IsDemo = true,
        });
        MailList.SelectedIndex = 0;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshInboxAsync(automatic: false);
    }

    private async Task RefreshInboxAsync(bool automatic)
    {
        if (WorkspaceProfile.IsDemonstration)
        {
            if (!automatic) StatusBarText.Text = "演示区展示测试邮件。真实邮箱需输入密码进入真实工作区后使用。";
            return;
        }
        if (_refreshInProgress) return;
        if (!_settings.Mail.IsConfigured())
        {
            if (!automatic) OpenConnectionSettings_Click(new Button { Tag = "MailSettings" }, new RoutedEventArgs());
            return;
        }
        _refreshInProgress = true;
        try
        {
            if (automatic)
            {
                try
                {
                    await ProcessInboxAsync();
                    try
                    {
                        var changed = await SyncTodoStatusesCoreAsync(allowInteractive: false);
                        if (changed > 0) StatusBarText.Text += $" To Do 状态更新 {changed} 项。";
                    }
                    catch (InvalidOperationException) { }
                    catch (Exception ex) { StatusBarText.Text += $" To Do 状态检查失败：{ex.Message}"; }
                }
                catch (Exception ex) { StatusBarText.Text = $"自动检查失败：{ex.Message}；将在下个周期重试。"; }
            }
            else
            {
                await RunBusyAsync(_settings.Model.IsEnabled() ? "正在读取并分析最近邮件…" : "正在读取最近邮件…", ProcessInboxAsync);
            }
        }
        finally { _refreshInProgress = false; await RunQueuedBudgetRefreshAsync(); }
    }

    private async Task ProcessInboxAsync()
    {
        var messages = await new ImapMailService().FetchRecentAsync(_settings.Mail, 50, _lifetimeCts.Token);
        await ProcessFetchedInboxAsync(messages);
    }

    private async Task ProcessFetchedInboxAsync(IReadOnlyList<MailMessageSnapshot> messages)
    {
        var savedTasks = await _todoStore.ReadAsync();
        var model = _settings.Model;
        var modelEnabled = model.IsEnabled();
        foreach (var demo in _items.Where(x => x.IsDemo).ToList()) _items.Remove(demo);
        var analyzed = 0;
        var analysisFailed = 0;
        var autoSynced = 0;
        var filtered = 0;
        var migrated = 0;
        var suspended = 0;
        var safetyHeld = 0;
        var pendingAnalysis = new List<MailMessageSnapshot>();
        foreach (var message in messages.DistinctBy(x => x.MessageId))
        {
            var existing = _items.FirstOrDefault(x => x.MessageId == message.MessageId);
            // Inspect before history and cache shortcuts, including already cached results.
            if (MailSafetyPolicy.Evaluate(message, _settings.Safety) is { } finding)
            {
                await _securityAudit.RecordAsync(message.MessageId, finding, _lifetimeCts.Token);
                await QueueQqRiskAsync(message.MessageId, finding);
                var held = existing ?? ActionItem.From(message, new IntentResult { TaskTitle = message.Subject });
                held.SecurityHoldCode = finding.Code;
                held.Reason = finding.Reason;
                held.Summary = finding.Reason;
                if (existing is null) { held.Status = ActionItemStatus.NeedsReview; _items.Add(held); }
                await _historyStore.UpsertAsync(held);
                safetyHeld++;
                continue;
            }
            if (existing is not null)
            {
                if (existing.Body != message.Body && ChineseTextRepair.ReadabilityScore(message.Body) > ChineseTextRepair.ReadabilityScore(existing.Body))
                {
                    existing.Body = message.Body;
                    existing.Subject = message.Subject; existing.Sender = message.Sender;
                    await _historyStore.UpsertAsync(existing);
                    if (ReferenceEquals(MailList.SelectedItem, existing)) MailList_SelectionChanged(MailList, null!);
                }
                if (existing.Status != ActionItemStatus.Unanalyzed || existing.SecurityHoldCode is not null || !modelEnabled) continue;
            }
            var linkedTask=savedTasks.FirstOrDefault(x=>x.SourceMessageId==message.MessageId);
            if(linkedTask is not null)
            {
                var restored=linkedTask.ToActionItem();restored.MessageId=message.MessageId;
                restored.Sender=message.Sender;restored.Subject=message.Subject;restored.Body=message.Body;restored.ReceivedAt=message.ReceivedAt;
                restored.TodoTaskId=linkedTask.RemoteId;restored.TodoListId=linkedTask.RemoteListId;
                if(linkedTask.DeletedAt is not null)restored.Status=ActionItemStatus.Ignored;
                if (existing is null) _items.Add(restored); else _items[_items.IndexOf(existing)] = restored;
                await _historyStore.UpsertAsync(restored);migrated++;continue;
            }
            if (_settings.Automation.Deduplicate)
            {
                var previous = await _stateStore.GetProcessedAsync(message.MessageId, TimeSpan.FromDays(30));
                if (previous is not null)
                {
                    var migratedItem = new ActionItem
                    {
                        MessageId = message.MessageId,
                        Sender = message.Sender,
                        Subject = message.Subject,
                        Body = message.Body,
                        ReceivedAt = message.ReceivedAt,
                        Summary = "该邮件已由早期版本处理，已恢复到本地历史视图。",
                        SuggestedTitle = message.Subject,
                        Confidence = 0,
                        Reason = "从旧版去重记录恢复。",
                        TodoTaskId = previous.TodoTaskId,
                        Status = previous.TodoTaskId is null ? ActionItemStatus.Ignored : ActionItemStatus.Synced,
                    };
                    if (existing is null) _items.Add(migratedItem); else _items[_items.IndexOf(existing)] = migratedItem;
                    await _historyStore.UpsertAsync(migratedItem);
                    migrated++;
                    continue;
                }
            }

            if (!modelEnabled)
            {
                var manual = ActionItem.From(message, new IntentResult { TaskTitle = message.Subject, Reason = "可手动加入本机待办。" });
                manual.Status = ActionItemStatus.Unanalyzed;
                _items.Add(manual);
                await _historyStore.UpsertAsync(manual);
                continue;
            }
            if ((await _analysisCache.GetAsync(AnalysisKey(message)))?.Failed == true) { suspended++; continue; }
            pendingAnalysis.Add(message);
        }

        var completedAnalysis = 0;
        using var analysisLimiter = new SemaphoreSlim(3, 3);
        var analysisService = new OpenAiCompatibleIntentService(_settings.TokenBudget);
        var analysisTasks = pendingAnalysis.Select(async message =>
        {
            await analysisLimiter.WaitAsync(_lifetimeCts.Token);
            try
            {
                if (!ReferenceEquals(model, _settings.Model) && !_settings.Model.IsEnabled())
                    return (Message: message, Result: (IntentResult?)null, Error: (Exception?)null);
                var key = AnalysisKey(message);
                var cached = await _analysisCache.GetAsync(key);
                if (cached?.Result is not null) return (Message: message, Result: (IntentResult?)cached.Result, Error: (Exception?)null);
                await _analysisCache.PutAsync(key, null, failed: true);
                if (!_settings.Model.IsEnabled())
                {
                    await _analysisCache.RemoveAsync(key);
                    return (Message: message, Result: (IntentResult?)null, Error: (Exception?)null);
                }
                var result = await analysisService.AnalyzeAsync(model, message, _settings.Automation.TodoFilterRules, _lifetimeCts.Token);
                await _analysisCache.PutAsync(key, result, failed: false);
                return (Message: message, Result: (IntentResult?)result, Error: (Exception?)null);
            }
            catch (TokenBudgetExceededException ex)
            {
                await _analysisCache.RemoveAsync(AnalysisKey(message));
                return (Message: message, Result: (IntentResult?)null, Error: (Exception?)ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (Message: message, Result: (IntentResult?)null, Error: (Exception?)ex);
            }
            finally
            {
                analysisLimiter.Release();
                var current = Interlocked.Increment(ref completedAnalysis);
                await Dispatcher.InvokeAsync(() => StatusBarText.Text = $"AI 正在分析邮件：{current}/{pendingAnalysis.Count}…");
            }
        }).ToArray();

        if (analysisTasks.Length > 0)
            StatusBarText.Text = $"开始并行分析 {analysisTasks.Length} 封新邮件…";

        var analysisResults = await Task.WhenAll(analysisTasks);
        foreach (var analysis in analysisResults)
        {
            if (!_settings.Model.IsEnabled()) break;
            if (analysis.Error is not null || analysis.Result is null)
            {
                analysisFailed++;
                continue;
            }

            var message = analysis.Message;
            var manual = _items.FirstOrDefault(x => x.MessageId == message.MessageId);
            if (manual is not null && manual.Status != ActionItemStatus.Unanalyzed) continue;
            var result = analysis.Result;
            analyzed++;
            var item = ActionItem.From(message, result);
            if (result.IsFiltered)
            {
                item.Status = ActionItemStatus.Filtered;
                await _stateStore.MarkProcessedAsync(item.MessageId, null);
                filtered++;
            }
            else if (!result.IsActionable)
            {
                item.Status = ActionItemStatus.NoAction;
            }
            else
            {
                var canAutoSync = _settings.Automation.Enabled && result.Confidence >= _settings.Automation.MinimumConfidence;
                if (canAutoSync)
                {
                    try
                    {
                        StatusBarText.Text = $"AI 分析完成，正在加入第 {autoSynced + 1} 项待办…";
                        await Dispatcher.Yield(DispatcherPriority.Background);
                        await AddMailToTasksAsync(item,_settings.TaskMode==TodoWorkspaceMode.Microsoft);
                        autoSynced++;
                    }
                    catch (Exception ex) when (_settings.Automation.FallbackToReview)
                    {
                        item.Status = ActionItemStatus.NeedsReview;
                        item.Reason += $" 自动同步失败，已转人工审核：{ex.Message}";
                    }
                }
            }
            if (manual is null) _items.Add(item); else _items[_items.IndexOf(manual)] = item;
            await _historyStore.UpsertAsync(item);
        }

        StatusBarText.Text = messages.Count == 0
            ? "收件箱中没有邮件。"
            : !modelEnabled ? $"已读取 {messages.Count} 封邮件，可手动加入本机待办。" :
                $"检查完成：读取 {messages.Count} 封，成功分析 {analyzed} 封，失败或额度不足 {analysisFailed} 封，暂停自动重试 {suspended} 封，风险待核查 {safetyHeld} 封，过滤 {filtered} 封，自动加入待办 {autoSynced} 项。";
        if (analysisResults.FirstOrDefault(x => x.Error is TokenBudgetExceededException).Error is TokenBudgetExceededException quotaError)
        {
            StatusBarText.Text = quotaError.Message;
            ModelStatusText.Text = "额度暂停";
            SetConnectionStatusBrush(ModelStatusText, ModelStatusDot, "WarningBrush");
        }
        else if (analyzed > 0)
        {
            ModelStatusText.Text = "连接成功";
            SetConnectionStatusBrush(ModelStatusText, ModelStatusDot, "SuccessBrush");
        }
        await ReloadTasksAsync();
        if (!_showingDashboard && !_showingWorkDashboard && !_showingTasks) ApplyView(_activeView);
    }

    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        if (MailList.SelectedItem is not ActionItem item || item.IsDemo || item.Status is not (ActionItemStatus.NeedsReview or ActionItemStatus.Unanalyzed)) return;
        await RunBusyAsync("正在保存到待办…", async () =>
        {
            await DemandSafeMailAsync(item);
            var manual = item.Status == ActionItemStatus.Unanalyzed || !_settings.Model.IsEnabled();
            if (!manual && _settings.Automation.TodoFilterRules.Count > 0)
            {
                var mail = new MailMessageSnapshot { MessageId = item.MessageId, Sender = item.Sender, Subject = item.Subject, Body = item.Body, ReceivedAt = item.ReceivedAt };
                var checkedIntent = await new OpenAiCompatibleIntentService(_settings.TokenBudget).AnalyzeAsync(_settings.Model, mail, _settings.Automation.TodoFilterRules, _lifetimeCts.Token);
                if (checkedIntent.IsFiltered)
                {
                    item.Status = ActionItemStatus.Filtered;
                    item.MatchedFilterRule = checkedIntent.MatchedFilterRule;
                    item.Reason = checkedIntent.Reason;
                    await _stateStore.MarkProcessedAsync(item.MessageId, null);
                    await _historyStore.UpsertAsync(item);
                    StatusBarText.Text = $"邮件命中过滤规则，未同步：{item.MatchedFilterRule}";
                    ApplyView(MailboxView.Filtered);
                    return;
                }
            }
            item.SuggestedTitle = TaskTitleBox.Text.Trim();
            item.DueDate = DueDatePicker.SelectedDate;
            item.Priority = (PriorityBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "中";
            if(string.IsNullOrWhiteSpace(item.SuggestedTitle))throw new InvalidOperationException("请先填写任务标题。");
            await AddMailToTasksAsync(item,!manual && _settings.TaskMode==TodoWorkspaceMode.Microsoft);
            await _historyStore.UpsertAsync(item);
            await PushWhenAllowedAsync();
            StatusBarText.Text = "已保存到本机待办。";
            TasksView_Click(this,new RoutedEventArgs());
            var task=_localTasks.FirstOrDefault(x=>x.SourceMessageId==item.MessageId);if(task is not null)TaskCenter.SelectTask(task.Id);
        });
    }

    private async void AuthorizeTodo_Click(object sender, RoutedEventArgs e)
    {
        if(_diagnosticMode)return;
        var clientId=TodoClientIdBox.Text.Trim();
        if(!Guid.TryParse(clientId,out _)){OpenTodoAuthorization_Click(sender,e);TodoAuthorizationText.Text="请填写有效的 Entra 应用 Client ID。";return;}
        await RunBusyAsync("正在打开微软个人账号授权…", async () =>
        {
            // Explicit login may occur in local mode, but cannot enable background synchronization.
            var configured=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(_settings))!;
            configured.Todo=new(){ClientId=clientId,ListName=string.IsNullOrWhiteSpace(TodoListNameBox.Text)?"工作":TodoListNameBox.Text.Trim()};
            _settings=configured;UpdateTaskMode();
            await _settingsStore.SaveAsync(configured);
            var account = await new MicrosoftTodoService(clientId).AuthorizeAsync(_lifetimeCts.Token);
            if(clientId!=_settings.Todo.ClientId)return;
            SetTodoAuthorizedAppearance(account);
            StatusBarText.Text = _settings.TaskMode==TodoWorkspaceMode.LocalOnly?"微软授权已保存；当前仅本机模式，仍不推送待办。":"Microsoft To Do 授权成功，双向同步已启用。";
            await PushWhenAllowedAsync();
        });
    }

    private async void SyncTodoStatus_Click(object sender, RoutedEventArgs e)
    {
        if(_settings.TaskMode!=TodoWorkspaceMode.Microsoft){StatusBarText.Text="本机待办无需微软同步。";return;}
        await RunBusyAsync("正在异步读取 Microsoft To Do 状态…", async () =>
        {
            var changed = await SyncTodoStatusesCoreAsync(allowInteractive: true);
            StatusBarText.Text = changed == 0 ? "Microsoft To Do 状态已是最新。" : $"已从 Microsoft To Do 更新 {changed} 项状态。";
            ApplyView(MailboxView.Synced);
        });
    }

    private async Task RefreshTodoStatusesAutomaticallyAsync()
    {
        // Mail/model work can run for minutes; completion sync must remain independent.
        // Coalesce activation/navigation/timer events without starting overlapping requests.
        if (_settings.TaskMode!=TodoWorkspaceMode.Microsoft || !_todoAuthorized || _todoStatusSyncInProgress
            || _lifetimeCts.IsCancellationRequested || DateTimeOffset.UtcNow-_lastTodoStatusCheck<TimeSpan.FromSeconds(10)) return;
        _lastTodoStatusCheck = DateTimeOffset.UtcNow;
        try
        {
            var changed = await SyncTodoStatusesCoreAsync(allowInteractive: false);
            if (changed > 0)
                StatusBarText.Text = $"Microsoft To Do 已自动回写 {changed} 项状态。";
        }
        catch (TodoAuthorizationRequiredException ex)
        {
            if(_settings.TaskMode!=TodoWorkspaceMode.Microsoft)return;
            _todoAuthorized = false;
            _todoStatusTimer.Stop();
            RefreshTaskModeAppearance();
            StatusBarText.Text = ex.Message;
        }
        catch (OperationCanceledException) when (_settings.TaskMode==TodoWorkspaceMode.LocalOnly || _lifetimeCts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StatusBarText.Text = $"To Do 后台状态检查失败，将自动重试：{ex.Message}";
        }
    }

    private async Task<int> SyncTodoStatusesCoreAsync(bool allowInteractive, CancellationToken cancellationToken = default)
    {
        if (_settings.TaskMode!=TodoWorkspaceMode.Microsoft || _todoStatusSyncInProgress) return 0;
        _todoStatusSyncInProgress = true;
        try
        {
            return await SynchronizeTaskWorkspaceAsync(cancellationToken);
        }
        finally { _todoStatusSyncInProgress = false; }
    }

    private async void Ignore_Click(object sender, RoutedEventArgs e)
    {
        if (MailList.SelectedItem is not ActionItem item) return;
        if (item.IsDemo) { _items.Remove(item); ApplyView(MailboxView.Inbox); return; }
        item.Status = ActionItemStatus.Ignored;
        await _stateStore.MarkProcessedAsync(item.MessageId, null);
        await _historyStore.UpsertAsync(item);
        StatusBarText.Text = "已归档到“忽略的邮件”。";
        ApplyView(MailboxView.Ignored);
    }

    private async void TestMail_Click(object sender, RoutedEventArgs e)
    {
        var mail = ReadMailSettings();
        await RunBusyAsync("正在测试 IMAP 连接…", async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await new ImapMailService().TestConnectionAsync(mail, timeout.Token);
            _settings.Mail = mail;
            await _settingsStore.SaveAsync(_settings);
            MailStatusText.Text = "连接成功";
            SetConnectionStatusBrush(MailStatusText, MailStatusDot, "SuccessBrush");
            ConfigurePolling();
            RefreshSetupAppearance();
            MailSetupFeedback.Text = "邮箱连接成功，配置已保存。";
            StatusBarText.Text = MailSetupFeedback.Text;
        });
    }

    private async void TestModel_Click(object sender, RoutedEventArgs e)
    {
        var model = ReadModelSettings();
        await RunBusyAsync("正在测试模型…", async () =>
        {
            if (!model.HasEndpoint()) throw new InvalidOperationException("请填写有效的 API Base URL 和模型名称。");
            if (!int.TryParse(ModelMaxTokensBox.Text, out var limit) || limit is < ModelConnectionSettings.MinimumOutputTokens or > ModelConnectionSettings.MaximumOutputTokens)
                throw new InvalidOperationException("最大输出 Token 应在 256 至 393216（384K）之间。");
            await new OpenAiCompatibleIntentService(_settings.TokenBudget).TestConnectionAsync(model, _lifetimeCts.Token);
            _settings.Model = model;
            await _settingsStore.SaveAsync(_settings);
            ModelStatusText.Text = "连接成功";
            SetConnectionStatusBrush(ModelStatusText, ModelStatusDot, "SuccessBrush");
            RefreshSetupAppearance();
            ModelSetupFeedback.Text = model.IsEnabled() ? "模型连接成功，配置已保存。" : "模型连接成功，已保存。自动分析仍处于关闭状态。";
            StatusBarText.Text = ModelSetupFeedback.Text;
        });
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
        var configured = ReadSettingsFromForm();
        configured.Qq = QqPanel.ReadForGeneralSave(out var qqWarning);
        configured.Quantum = QuantumPanel.ReadForGeneralSave(out var quantumWarning);
        PreserveNotificationProfiles(configured);
        _settings = configured;
        UpdateTaskMode();
        await _settingsStore.SaveAsync(_settings);
        RefreshSetupAppearance();
        _ = ConfigureQqAsync();
        _ = ConfigureQuantumAsync();
        try { if (!_inPresentation) WindowsStartupService.Apply(_settings.StartWithWindows); }
        catch (Exception ex) { StatusBarText.Text = $"开机启动设置失败：{ex.Message}"; }
        UpdatePolicySummary();
        ConfigurePolling();
        await RestoreTodoAuthorizationStateAsync();
        SettingsOverlay.Visibility = Visibility.Collapsed;
        _lastSummaryCheck = DateTime.MinValue;
        StatusBarText.Text = (_pollTimer.IsEnabled ? $"设置已保存；每 {_settings.Automation.PollingIntervalMinutes} 分钟自动检查邮箱。" : "设置已安全保存。")
            + (qqWarning.Length > 0 ? " " + qqWarning : "") + (quantumWarning.Length > 0 ? " " + quantumWarning : "");
        }
        catch (Exception ex) { StatusBarText.Text = $"设置未保存：{ex.Message}"; }
    }

    private void PreserveNotificationProfiles(AppSettings configured)
    {
        // Preserve the live profile (and pending binding challenge) when only other settings
        // changed. Never print or persist these in-memory comparison strings.
        if (System.Text.Json.JsonSerializer.Serialize(configured.Qq) == System.Text.Json.JsonSerializer.Serialize(_settings.Qq)) configured.Qq = _settings.Qq;
        if (System.Text.Json.JsonSerializer.Serialize(configured.Quantum) == System.Text.Json.JsonSerializer.Serialize(_settings.Quantum)) configured.Quantum = _settings.Quantum;
    }

    private async Task<bool> RunBusyAsync(string message, Func<Task> operation)
    {
        if (_busy) { StatusBarText.Text = "已有任务正在后台执行，请稍候。"; return false; }
        _busy = true;
        StatusBarText.Text = message;
        await Dispatcher.Yield(DispatcherPriority.Background);
        try { await operation(); return true; }
        catch (Exception ex) { StatusBarText.Text = $"操作失败：{ex.Message}"; if (!_workspaceLocked) MessageBox.Show(this, ex.Message, "邮箱助手", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
        finally { _busy = false; await RunQueuedBudgetRefreshAsync(); }
    }

    private void MailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MailList.SelectedItem is not ActionItem item) return;
        SenderText.Text = ChineseTextRepair.Repair(item.Sender); SubjectText.Text = ChineseTextRepair.Repair(item.Subject);
        MailSummaryText.Text = ChineseTextRepair.Repair(item.Summary); OriginalBodyText.Text = ChineseTextRepair.Repair(item.Body);
        TaskTitleBox.Text = item.SuggestedTitle; DueDatePicker.SelectedDate = item.DueDate;
        PriorityBox.SelectedIndex = item.Priority switch { "高" => 2, "低" => 0, _ => 1 };
        ConfidenceText.Text = item.Status == ActionItemStatus.Unanalyzed ? "—" : $"{item.Confidence:0}%";
        ReasonText.Text = item.Status == ActionItemStatus.Filtered && !string.IsNullOrWhiteSpace(item.MatchedFilterRule)
            ? $"命中规则：{item.MatchedFilterRule}\n{item.Reason}"
            : item.Reason;
        ReviewHintText.Text = item.StatusText;
        var completedTodoState = item.Status == ActionItemStatus.Completed;
        var syncedTodoState = item.Status == ActionItemStatus.Synced;
        ReviewHintBorder.SetResourceReference(Border.BackgroundProperty, completedTodoState ? "SuccessSubtleBrush" : "InfoSubtleBrush");
        ReviewHintText.SetResourceReference(TextBlock.ForegroundProperty, completedTodoState ? "SuccessBrush" : "InfoBrush");
        SyncButton.Content = item.Status switch
        {
            ActionItemStatus.Synced => "已同步到 To Do",
            ActionItemStatus.Completed => "待办已完成",
            ActionItemStatus.NoAction => "AI 判断无需同步",
            ActionItemStatus.Filtered => "命中过滤规则，不同步",
            ActionItemStatus.Ignored => "邮件已忽略",
            ActionItemStatus.LocalPending => "已加入本机待办",
            ActionItemStatus.Unanalyzed => "加入本机待办",
            _ => _settings.TaskMode==TodoWorkspaceMode.LocalOnly?"加入本机待办":"加入待办并同步",
        };
        var canSync = item.Status is (ActionItemStatus.NeedsReview or ActionItemStatus.Unanalyzed) && !item.IsDemo && item.SecurityHoldCode is null;
        SyncButton.IsEnabled = true;
        SyncButton.IsHitTestVisible = canSync;
        SyncButton.Focusable = canSync;
        SyncButton.SetResourceReference(Button.BackgroundProperty, completedTodoState ? "SuccessSubtleBrush" : syncedTodoState ? "InfoSubtleBrush" : canSync ? "PrimaryBrush" : "ControlBrush");
        if (canSync) SyncButton.Foreground = System.Windows.Media.Brushes.White;
        else SyncButton.SetResourceReference(Button.ForegroundProperty, completedTodoState ? "SuccessBrush" : syncedTodoState ? "InfoBrush" : "MutedBrush");
        IgnoreButton.IsEnabled = item.IsDemo || item.Status is ActionItemStatus.NeedsReview or ActionItemStatus.NoAction or ActionItemStatus.Unanalyzed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder is not null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_changingNavigationSearch) return;
        if(_showingTasks){TaskCenter.SetSearch(SearchBox.Text);return;}
        if (!IsLoaded || _showingTasks || _showingFilterRules || _showingDashboard || _showingWorkDashboard) return;
        ApplyView(_activeView);
    }

    private void InboxView_Click(object sender, RoutedEventArgs e) => ApplyView(MailboxView.Inbox);
    private void SyncedView_Click(object sender, RoutedEventArgs e) => ApplyView(MailboxView.Synced);
    private void FilteredView_Click(object sender, RoutedEventArgs e) => ApplyView(MailboxView.Filtered);
    private void IgnoredView_Click(object sender, RoutedEventArgs e) => ApplyView(MailboxView.Ignored);

    private void FilterRulesView_Click(object sender, RoutedEventArgs e)
    {
        HideTasks();
        _showingWorkDashboard = false;
        WorkDashboardWorkspace.Visibility = Visibility.Collapsed;
        SetNavigationState(WorkDashboardButton, false);
        _showingDashboard = false;
        DashboardWorkspace.Visibility = Visibility.Collapsed;
        SetNavigationState(DashboardButton, false);
        _showingFilterRules = true;
        FilterRulesWorkspace.Visibility = Visibility.Visible;
        SettingsOverlay.Visibility = Visibility.Collapsed;
        SetNavigationState(InboxViewButton, false);
        SetNavigationState(SyncedViewButton, false);
        SetNavigationState(FilteredViewButton, false);
        SetNavigationState(IgnoredViewButton, false);
        SetNavigationState(FilterRulesButton, true);
        FilterRuleInputBox.Focus();
    }

    private void ApplyView(MailboxView viewMode)
    {
        if (!IsLoaded) return;
        HideTasks();
        _showingWorkDashboard = false;
        WorkDashboardWorkspace.Visibility = Visibility.Collapsed;
        SetNavigationState(WorkDashboardButton, false);
        _showingDashboard = false;
        DashboardWorkspace.Visibility = Visibility.Collapsed;
        SetNavigationState(DashboardButton, false);
        _showingFilterRules = false;
        FilterRulesWorkspace.Visibility = Visibility.Collapsed;
        _activeView = viewMode;
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(MailList.ItemsSource);
        view.Filter = value => value is ActionItem item
            && viewMode switch
            {
                MailboxView.Inbox => item.Status is not ActionItemStatus.Ignored and not ActionItemStatus.Filtered,
                MailboxView.Synced => item.Status is ActionItemStatus.Synced or ActionItemStatus.Completed or ActionItemStatus.LocalPending,
                MailboxView.Filtered => item.Status == ActionItemStatus.Filtered,
                MailboxView.Ignored => item.Status == ActionItemStatus.Ignored,
                _ => false,
            }
            && (string.IsNullOrWhiteSpace(SearchBox.Text) || $"{item.Sender}{item.Subject}{item.Summary}{item.SuggestedTitle}".Contains(SearchBox.Text, StringComparison.OrdinalIgnoreCase));
        view.Refresh();
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(new SortDescription(nameof(ActionItem.ReceivedAt), ListSortDirection.Descending));

        ListTitleText.Text = viewMode switch
        {
            MailboxView.Inbox => "收件箱（最近 50 封）",
            MailboxView.Synced => "已加入待办的邮件",
            MailboxView.Filtered => "命中过滤规则的邮件",
            MailboxView.Ignored => "已忽略的邮件",
            _ => "邮件",
        };
        SetNavigationState(InboxViewButton, viewMode == MailboxView.Inbox);
        SetNavigationState(SyncedViewButton, viewMode == MailboxView.Synced);
        SetNavigationState(FilteredViewButton, viewMode == MailboxView.Filtered);
        SetNavigationState(IgnoredViewButton, viewMode == MailboxView.Ignored);
        SetNavigationState(FilterRulesButton, false);

        MailList.SelectedIndex = view.IsEmpty ? -1 : 0;
        if (view.IsEmpty) ClearDetails(viewMode);
    }

    private static void SetNavigationState(Button button, bool selected)
    {
        if (selected) button.SetResourceReference(Button.BackgroundProperty, "AccentSubtleBrush");
        else button.Background = System.Windows.Media.Brushes.Transparent;
        button.SetResourceReference(Button.ForegroundProperty, selected ? "AccentBrush" : "InkBrush");
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void ClearDetails(MailboxView viewMode)
    {
        SenderText.Text = "当前列表为空";
        SubjectText.Text = viewMode switch
        {
            MailboxView.Synced => "尚无已加入待办的邮件",
            MailboxView.Filtered => "尚无命中过滤规则的邮件",
            MailboxView.Ignored => "尚无忽略邮件",
            _ => "刷新邮箱后，邮件会显示在这里",
        };
        MailSummaryText.Text = "";
        OriginalBodyText.Text = "没有可显示的邮件。";
        TaskTitleBox.Text = "";
        DueDatePicker.SelectedDate = null;
        ConfidenceText.Text = "—";
        ReasonText.Text = "—";
        SyncButton.IsEnabled = true;
        SyncButton.IsHitTestVisible = false;
        SyncButton.Focusable = false;
        SyncButton.SetResourceReference(Button.BackgroundProperty, "ControlBrush");
        SyncButton.SetResourceReference(Button.ForegroundProperty, "MutedBrush");
        IgnoreButton.IsEnabled = false;
    }

    private void ConfigurePolling()
    {
        _pollTimer.Stop();
        if (WorkspaceProfile.IsDemonstration || !_settings.Automation.PollingEnabled || !_settings.Mail.IsConfigured()) return;
        _pollTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(_settings.Automation.PollingIntervalMinutes, 1, 60));
        _pollTimer.Start();
    }

    private void ConfigureTodoStatusPolling()
    {
        _todoStatusTimer.Stop();
        if (_settings.TaskMode==TodoWorkspaceMode.Microsoft && _todoAuthorized && !string.IsNullOrWhiteSpace(_settings.Todo.ClientId))
            _todoStatusTimer.Start();
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => SettingsOverlay.Visibility = Visibility.Visible;
    private void CloseSettings_Click(object sender, RoutedEventArgs e)
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        AppearanceBox.SelectedIndex = (int)_settings.Appearance;
        ApplyAppearance(_settings.Appearance);
    }
    private void AutoSyncBox_Click(object sender, RoutedEventArgs e) => UpdatePolicySummary();
    private void ThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (ThresholdValueText is not null) { ThresholdValueText.Text = $"{e.NewValue:0}%"; UpdatePolicySummary(); } }

    private async void AddFilterRule_Click(object sender, RoutedEventArgs e)
    {
        var rule = FilterRuleInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(rule)) { StatusBarText.Text = "请先填写过滤规则。"; return; }
        if (_filterRules.Any(x => string.Equals(x, rule, StringComparison.OrdinalIgnoreCase))) { StatusBarText.Text = "该过滤规则已经存在。"; return; }
        _filterRules.Add(rule);
        FilterRuleInputBox.Clear();
        FilterRulesList.SelectedItem = rule;
        await PersistFilterRulesAsync();
        StatusBarText.Text = "过滤规则已添加并生效。";
    }

    private async void DeleteFilterRule_Click(object sender, RoutedEventArgs e)
    {
        if (FilterRulesList.SelectedItem is not string rule) { StatusBarText.Text = "请先选择要删除的过滤规则。"; return; }
        _filterRules.Remove(rule);
        await PersistFilterRulesAsync();
        StatusBarText.Text = "过滤规则已删除。";
    }

    private async Task PersistFilterRulesAsync()
    {
        _settings.Automation.TodoFilterRules = _filterRules.ToList();
        await _settingsStore.SaveAsync(_settings);
        UpdatePolicySummary();
    }

    private async Task RestoreTodoAuthorizationStateAsync()
    {
        if(_diagnosticMode||_settings.TaskMode!=TodoWorkspaceMode.Microsoft){UpdateTaskMode();return;}
        _todoAuthorized = false;
        _todoStatusTimer.Stop();
        RefreshTaskModeAppearance();
        var clientId=_settings.Todo.ClientId;
        if (string.IsNullOrWhiteSpace(_settings.Todo.ClientId))
        {
            return;
        }
        try
        {
            var account = await new MicrosoftTodoService(clientId).GetCachedAccountAsync();
            if (clientId==_settings.Todo.ClientId&&!string.IsNullOrWhiteSpace(account)) SetTodoAuthorizedAppearance(account);
        }
        catch { }
    }

    private void SetTodoAuthorizedAppearance(string account)
    {
        _todoAuthorized = true;
        _todoAccountName=account;
        RefreshTaskModeAppearance();
        if(!_diagnosticMode)ConfigureTodoStatusPolling();
    }

    private void MailPresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingMailSettings || ImapHostBox is null || ImapPortBox is null || ImapSecurityBox is null) return;
        if(MailPresetBox.SelectedIndex is not (0 or 1))return; // Custom selection must preserve every field.
        ImapHostBox.Text = MailPresetBox.SelectedIndex==0?"imap.qq.com":"imap.exmail.qq.com";
        ImapPortBox.Text = "993"; ImapSecurityBox.SelectedIndex = 0;
    }

    private void ImapHostBox_TextChanged(object sender,TextChangedEventArgs e)
    {
        if(_applyingMailSettings||MailPresetBox is null||ImapHostBox is null)return;
        var expected=MailPresetBox.SelectedIndex switch{0=>"imap.qq.com",1=>"imap.exmail.qq.com",_=>null};
        if(expected is not null&&!string.Equals(ImapHostBox.Text.Trim(),expected,StringComparison.OrdinalIgnoreCase))MailPresetBox.SelectedIndex=2;
    }

    private void ApplySettingsToForm()
    {
        SensitiveKeywordsBox.Text = string.Join(Environment.NewLine, _settings.Safety.SensitiveKeywords);
        QqPanel.Configure(_settings.Qq);
        QuantumPanel.Configure(_settings.Quantum);
        _applyingMailSettings=true;
        try
        {
            MailPresetBox.SelectedIndex=(int)_settings.Mail.ResolvePreset();
            ImapHostBox.Text = _settings.Mail.Host; ImapPortBox.Text = _settings.Mail.Port.ToString(); ImapSecurityBox.SelectedIndex = (int)_settings.Mail.Security;
        }
        finally{_applyingMailSettings=false;}
        MailUsernameBox.Text = _settings.Mail.Username; MailPasswordBox.Password = _settings.Mail.AuthorizationCode;
        ModelBaseUrlBox.Text = _settings.Model.BaseUrl; ModelNameBox.Text = _settings.Model.Model; ModelApiKeyBox.Password = _settings.Model.ApiKey;
        ModelEnabledBox.IsChecked = _settings.Model.Enabled ?? _settings.Model.IsEnabled();
        ModelMaxTokensBox.Text = _settings.Model.MaxOutputTokens.ToString(); ModelJsonModeBox.IsChecked = _settings.Model.JsonMode;
        TrayEnabledBox.IsChecked = _settings.MinimizeToTray;
        AppearanceBox.SelectedIndex = Enum.IsDefined(_settings.Appearance) ? (int)_settings.Appearance : 0;
        ApplyAppearance(ReadAppearance());
        UpdateTaskMode();
        TodoClientIdBox.Text = _settings.Todo.ClientId; TodoListNameBox.Text = _settings.Todo.ListName;
        AutoSyncBox.IsChecked = _settings.Automation.Enabled; ThresholdSlider.Value = _settings.Automation.MinimumConfidence;
        DeduplicateBox.IsChecked = _settings.Automation.Deduplicate; FallbackReviewBox.IsChecked = _settings.Automation.FallbackToReview;
        PollingEnabledBox.IsChecked = _settings.Automation.PollingEnabled;
        StartWithWindowsBox.IsChecked = _settings.StartWithWindows;
        if (_inPresentation)
        {
            BrandSubtitle.Text = "演示工作区 · 原账号已暂停";
            StartWithWindowsBox.Visibility = Visibility.Collapsed;
        }
        StartupTestBox.IsChecked = _settings.TestConnectionsOnStartup;
        WeeklySummaryBox.IsChecked = _settings.Reports.WeeklyEnabled;
        MonthlySummaryBox.IsChecked = _settings.Reports.MonthlyEnabled;
        QuarterlySummaryBox.IsChecked = _settings.Reports.QuarterlyEnabled;
        YearlySummaryBox.IsChecked = _settings.Reports.YearlyEnabled;
        WeeklyQqBox.IsChecked = _settings.Reports.WeeklyToQq;
        WeeklyQuantumBox.IsChecked = _settings.Reports.WeeklyToQuantum;
        RefreshReportDeliveryStatus();
        SummaryHourBox.Text = _settings.Reports.Hour.ToString();
        ReportDirectoryBox.Text = string.IsNullOrWhiteSpace(_settings.Reports.OutputDirectory) ? _workReports.DefaultDirectory : _settings.Reports.OutputDirectory;
        PollingIntervalBox.SelectedItem = PollingIntervalBox.Items.Cast<ComboBoxItem>().FirstOrDefault(x => int.TryParse(x.Tag?.ToString(), out var minutes) && minutes == _settings.Automation.PollingIntervalMinutes) ?? PollingIntervalBox.Items[1];
        _filterRules.Clear();
        foreach (var rule in _settings.Automation.TodoFilterRules ?? []) if (!string.IsNullOrWhiteSpace(rule)) _filterRules.Add(rule.Trim());
        RefreshSetupAppearance();
        AutoLockBox.SelectedIndex = IdleLockPolicy.Normalize(_settings.AutoLockMinutes) switch { 10 => 1, 0 => 2, _ => 0 };
    }

    private MailConnectionSettings ReadMailSettings() => new()
    {
        Preset = MailPresetBox.SelectedIndex switch { 0 => MailProviderPreset.QQ, 1 => MailProviderPreset.TencentEnterprise, _ => MailProviderPreset.Custom },
        Host = ImapHostBox.Text.Trim(), Port = int.TryParse(ImapPortBox.Text, out var port) ? port : 0,
        Security = (MailSecurityMode)Math.Max(0, ImapSecurityBox.SelectedIndex),
        Username = MailUsernameBox.Text.Trim(), AuthorizationCode = MailPasswordBox.Password,
    };

    private ModelConnectionSettings ReadModelSettings() => new()
    {
        Enabled = ModelEnabledBox.IsChecked == true,
        BaseUrl = ModelBaseUrlBox.Text.Trim().TrimEnd('/'), Model = ModelNameBox.Text.Trim(), ApiKey = ModelApiKeyBox.Password,
        MaxOutputTokens = int.TryParse(ModelMaxTokensBox.Text, out var limit) && limit is >= ModelConnectionSettings.MinimumOutputTokens and <= ModelConnectionSettings.MaximumOutputTokens
            ? limit : _settings.Model.MaxOutputTokens,
        JsonMode = ModelJsonModeBox.IsChecked == true,
    };

    private AppSettings ReadSettingsFromForm() => new()
    {
        StartWithWindows = StartWithWindowsBox.IsChecked == true,
        MinimizeToTray = TrayEnabledBox.IsChecked == true,
        AutoLockMinutes = AutoLockBox.SelectedIndex switch { 1 => 10, 2 => 0, _ => 5 },
        TaskMode=_settings.TaskMode,
        Appearance = ReadAppearance(),
        TokenBudget = _settings.TokenBudget,
        Safety = ReadSafetySettings(),
        Qq = _settings.Qq,
        Quantum = _settings.Quantum,
        TestConnectionsOnStartup = StartupTestBox.IsChecked == true,
        Reports = new() { WeeklyEnabled = WeeklySummaryBox.IsChecked == true, MonthlyEnabled = MonthlySummaryBox.IsChecked == true,
            QuarterlyEnabled = QuarterlySummaryBox.IsChecked == true, YearlyEnabled = YearlySummaryBox.IsChecked == true,
            WeeklyToQq = WeeklyQqBox.IsChecked == true, WeeklyToQuantum = WeeklyQuantumBox.IsChecked == true,
            Hour = int.TryParse(SummaryHourBox.Text, out var hour) ? Math.Clamp(hour, 0, 23) : 17, OutputDirectory=ReportDirectoryBox.Text.Trim() },
        Mail = ReadMailSettings(),
        Model = ReadModelSettings(),
        Todo = new() { ClientId = TodoClientIdBox.Text.Trim(), ListName = string.IsNullOrWhiteSpace(TodoListNameBox.Text) ? "工作" : TodoListNameBox.Text.Trim() },
        Automation = new() { Enabled = AutoSyncBox.IsChecked == true, MinimumConfidence = (int)ThresholdSlider.Value, Deduplicate = DeduplicateBox.IsChecked == true, FallbackToReview = FallbackReviewBox.IsChecked == true, PollingEnabled = PollingEnabledBox.IsChecked == true, PollingIntervalMinutes = int.TryParse((PollingIntervalBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var pollMinutes) ? pollMinutes : 5, TodoFilterRules = _filterRules.ToList() },
    };

    private async Task TestSavedConnectionsAsync()
    {
        StatusBarText.Text = "正在后台恢复登录并测试已保存的连接…";
        var settings = _settings;
        async Task TestMailAsync()
        {
            if (!settings.Mail.IsConfigured()) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await new ImapMailService().TestConnectionAsync(settings.Mail, timeout.Token);
                MailStatusText.Text = "连接成功";
                SetConnectionStatusBrush(MailStatusText, MailStatusDot, "SuccessBrush");
            }
            catch (Exception ex) { MailStatusText.Text = "连接失败"; MailStatusText.ToolTip = ex.Message; }
        }
        async Task TestModelAsync()
        {
            if (!settings.Model.IsEnabled()) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await new OpenAiCompatibleIntentService(settings.TokenBudget).TestConnectionAsync(settings.Model, timeout.Token);
                ModelStatusText.Text = "连接成功";
                SetConnectionStatusBrush(ModelStatusText, ModelStatusDot, "SuccessBrush");
            }
            catch (TokenBudgetExceededException ex) { ModelStatusText.Text = "额度暂停"; ModelStatusText.ToolTip = ex.Message; }
            catch (Exception ex) { ModelStatusText.Text = "连接失败"; ModelStatusText.ToolTip = ex.Message; }
        }
        async Task TestTodoAsync()
        {
            if(settings.TaskMode!=TodoWorkspaceMode.Microsoft)return;
            if (string.IsNullOrWhiteSpace(settings.Todo.ClientId)) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token,_cloudModeCts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var account = await new MicrosoftTodoService(settings.Todo.ClientId).TestConnectionAsync(timeout.Token);
                if(settings.Todo.ClientId==_settings.Todo.ClientId)SetTodoAuthorizedAppearance(account);
            }
            catch (OperationCanceledException) when (_settings.TaskMode==TodoWorkspaceMode.LocalOnly) { }
            catch (Exception ex) { if(_settings.TaskMode==TodoWorkspaceMode.Microsoft){RefreshTaskModeAppearance();TodoStatusPanel.ToolTip = "微软连接需检查："+ex.Message;} }
        }
        await Task.WhenAll(TestMailAsync(), TestModelAsync(), TestTodoAsync());
        StatusBarText.Text = "启动连接测试完成，详情见顶部连接状态；已保存的授权码和 API Key 会继续保留。";
    }

    private async void GenerateWorkReports_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettings(out var configured)) return;
        _settings = configured;
        UpdateTaskMode();
        await _settingsStore.SaveAsync(_settings);
        await GenerateWorkReportsAsync(force: true);
    }

    private async Task GenerateWorkReportsAsync(bool force = false)
    {
        if (_inPresentation && !force && _localTasks.Count == 0) return;
        var now = WorkSummaryService.Now;
        if (_summaryInProgress || _busy || _refreshInProgress)
        { if (force) StatusBarText.Text = "正在处理其他任务，请稍后生成总结。"; return; }
        if (!force && now - _lastSummaryCheck < TimeSpan.FromMinutes(5)) return;
        var settings = _settings;
        var reports = WorkSummaryService.GetReports(settings.Reports, now, force);
        if (reports.Count == 0)
        { if (force) StatusBarText.Text = "请至少勾选一种总结类型。"; return; }
        _summaryInProgress = true;
        GenerateReportsButton.IsEnabled=false;
        GenerateReportsButton.Content="正在生成…";
        _lastSummaryCheck = now;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var result=await _workReports.GenerateAsync(settings.Reports,now,force,timeout.Token);
            // Reports may already exist when a channel is first configured or temporarily offline.
            // Queue on every eligible check; durable per-channel period keys prevent duplicate sends.
            await QueueQqReportsAsync(reports, now);
            await QueueQuantumReportsAsync(reports, now);
            await SendWeChatWeeklyReportsAsync(reports, now, timeout.Token);
            if (force) await Task.WhenAll(DispatchQqAsync(), DispatchQuantumAsync());
            RefreshReportDeliveryStatus();
            if(result.Generated>0||force)
                StatusBarText.Text=$"工作总结已保存到本机，{result.Exported} 组 HTML + Markdown 已写入，不调用模型。"
                    + " 渠道就绪与送达情况见工作总结和各渠道通知记录。"
                    +(result.Warnings.Count>0?" "+string.Join("；",result.Warnings):"");
            await ReloadTasksAsync();
            if (result.Generated > 0 || force) ReportFeedback.Text = $"本机报告已生成；QQ：{ReportDeliveryPolicy.QqReadiness(_settings, _qqService?.Connected == true)}；量子密信：{ReportDeliveryPolicy.QuantumReadiness(_settings, _quantumService?.Connected == true)}；微信周报：{WeChatReportReadiness()}。同一周期不会重复推送。";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_lifetimeCts.IsCancellationRequested)
        {
            StatusBarText.Text = $"工作总结未完成，请检查保存目录后手动重试：{ex.Message}";
        }
        catch (OperationCanceledException) { }
        finally { _summaryInProgress = false;GenerateReportsButton.IsEnabled=true;GenerateReportsButton.Content="生成并按设置发送"; }
    }

    private void BrowseReportDirectory_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择工作总结保存目录",Multiselect=false};
        if(dialog.ShowDialog(this)==true)ReportDirectoryBox.Text=dialog.FolderName;
    }

    private string AnalysisKey(MailMessageSnapshot message)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{_settings.Mail.Host.ToLowerInvariant()}|{_settings.Mail.Username.ToLowerInvariant()}|{message.MessageId}")));

    private async void DashboardView_Click(object sender, RoutedEventArgs e)
    {
        HideTasks();
        _showingWorkDashboard = false;
        WorkDashboardWorkspace.Visibility = Visibility.Collapsed;
        SetNavigationState(WorkDashboardButton, false);
        _showingDashboard = true;
        _showingFilterRules = false;
        FilterRulesWorkspace.Visibility = Visibility.Collapsed;
        DashboardWorkspace.Visibility = Visibility.Visible;
        SettingsOverlay.Visibility = Visibility.Collapsed;
        foreach (var button in new[] { InboxViewButton, SyncedViewButton, FilteredViewButton, FilterRulesButton, IgnoredViewButton })
            SetNavigationState(button, false);
        SetNavigationState(DashboardButton, true);
        await Dashboard.RefreshAsync(_settings, _items.ToList(), _diagnosticMode);
        if (_showingDashboard) UiMotion.SwitchPage(Dashboard);
    }

    private void WorkDashboardView_Click(object sender, RoutedEventArgs e)
    {
        HideTasks();
        _showingDashboard = false; _showingWorkDashboard = true; _showingFilterRules = false;
        DashboardWorkspace.Visibility = Visibility.Collapsed; FilterRulesWorkspace.Visibility = Visibility.Collapsed;
        WorkDashboardWorkspace.Visibility = Visibility.Visible; SettingsOverlay.Visibility = Visibility.Collapsed;
        foreach (var button in new[] { DashboardButton, InboxViewButton, SyncedViewButton, FilteredViewButton, FilterRulesButton, IgnoredViewButton }) SetNavigationState(button, false);
        SetNavigationState(WorkDashboardButton, true);
        WorkDashboard.Refresh(DashboardItems());
        UiMotion.SwitchPage(WorkDashboard);
    }

    private void OpenPolicy_Click(object sender, RoutedEventArgs e)
    {
        PolicyPanel.Visibility = Visibility.Visible;
        PolicyPeekButton.Visibility = Visibility.Collapsed;
        _policyTimer.Stop(); _policyTimer.Start();
        UiMotion.Enter(PolicyPanel);
    }
    private void ClosePolicy_Click(object sender, RoutedEventArgs e) => CollapsePolicy();
    private void CollapsePolicy()
    {
        _policyTimer.Stop(); PolicyPanel.Visibility = Visibility.Collapsed; PolicyPeekButton.Visibility = Visibility.Visible;
    }

    private void UpdatePolicySummary()
    {
        if (SyncModeText is null) return;
        var enabled = AutoSyncBox.IsChecked == true;
        SyncModeText.Text = _settings.TaskMode==TodoWorkspaceMode.LocalOnly?"仅本机 · 不推送微软":"本机 + 微软双向同步";
        var polling = PollingEnabledBox?.IsChecked == true ? $"；每 {((PollingIntervalBox?.SelectedItem as ComboBoxItem)?.Tag ?? "5")} 分钟检查" : "；手动检查";
        var filters = _filterRules.Count > 0 ? $"；{_filterRules.Count} 条过滤规则" : "";
        ThresholdSummaryText.Text = (!_settings.Model.IsEnabled() ? "手动整理邮件" : enabled ? $"置信度 ≥ {ThresholdSlider.Value:0}% 自动加入待办；异常转人工" : "行动项进入审核队列") + polling + filters;
        if (PolicyPeekButton is not null) PolicyPeekButton.ToolTip = SyncModeText.Text + "\n" + ThresholdSummaryText.Text;
        ReviewHintText.Text = enabled ? $"置信度 ≥ {ThresholdSlider.Value:0}% 自动加入待办" : "人工审核后加入待办";
    }
}
