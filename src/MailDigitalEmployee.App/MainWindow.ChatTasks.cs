using System.Windows;
using System.Windows.Threading;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private readonly DispatcherTimer _chatReminderTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _checkingChatReminders;

    private void InitializeChatTaskExperience()
    {
        _chatReminderTimer.Tick += async (_, _) => await CheckChatRemindersAsync();
        Closed += (_, _) => _chatReminderTimer.Stop();
    }

    private async Task<string> QueryChatTodoAsync(ChatTodoQuery query, CancellationToken ct)
    {
        try
        {
            var tasks = query.Start is null ? [] : await _todoStore.ReadAsync();
            ct.ThrowIfCancellationRequested();
            return query.Format(tasks, _settings.Safety);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return "待办暂时无法读取，请在邮箱助手的待办页面检查。"; }
    }

    private Task<string> HandleChatTaskAsync(string channel, string replyKey, string message, DateTimeOffset receivedAt,
        Func<bool> enabled, Func<bool> allowCreation, CancellationToken ct) => Dispatcher.InvokeAsync(async () =>
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var settings = _settings;
        if (WorkspaceProfile.IsDemonstration && !message.StartsWith(WorkspaceProfile.TestPrefix, StringComparison.Ordinal))
            return "【测试】演示模式只处理以【测试】开头的消息，例如【测试】明天上午九点参加培训。";
        if (WorkspaceProfile.IsDemonstration) message = message[WorkspaceProfile.TestPrefix.Length..];
        try
        {
            var inbox = new ChatTaskInbox(_todoStore, _securityAudit);
            var result = await inbox.AcceptAsync(channel, replyKey, message, receivedAt, settings.Safety,
                (text, when, token) => new OpenAiCompatibleIntentService(settings.TokenBudget).AnalyzeChatTaskAsync(settings.Model, text, when, token),
                () => enabled() && ReferenceEquals(_settings.Safety, settings.Safety), timeout.Token,
                () => _settings.TaskMode == TodoWorkspaceMode.Microsoft, allowCreation, QueryChatTodoAsync);
            if (result.StartsWith("已添加", StringComparison.Ordinal))
            {
                StatusBarText.Text = "已收到一项聊天待办。";
                var detail = result["已添加一项本机待办".Length..];
                var key = ChatTaskInbox.SourceKey(channel, replyKey);
                var task = (await _todoStore.ReadAsync()).SingleOrDefault(x => x.SourceMessageId == key);
                if (task?.CloudEnabled == true)
                {
                    var queued = !_todoAuthorized ? "等待微软授权，待办已加入 Microsoft To Do 同步队列" : "待办已加入 Microsoft To Do 同步队列";
                    if (_todoAuthorized && _settings.TaskMode == TodoWorkspaceMode.Microsoft)
                    {
                        try
                        {
                            await SyncTodoStatusesCoreAsync(false, timeout.Token);
                            var updated = (await _todoStore.ReadAsync()).SingleOrDefault(x => x.Id == task.Id);
                            if (updated?.RemoteId is not null && !updated.NeedsPush) queued = "已推送到 Microsoft To Do";
                            else if (updated?.CreateUncertain == true) queued = "微软创建结果待确认，请检查 To Do 清单";
                            else if (_settings.TaskMode == TodoWorkspaceMode.LocalOnly) queued = "待办已保存，微软同步随仅本机模式暂停";
                        }
                        catch (TodoAuthorizationRequiredException) { queued = "微软授权需要更新，待办已加入同步队列"; }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested || _lifetimeCts.IsCancellationRequested) { throw; }
                        catch { }
                    }
                    result = queued + detail;
                }
                try { await ReloadTasksAsync(); }
                catch { StatusBarText.Text = "聊天待办已保存，请重新打开待办列表。"; }
            }
            else if (result.Contains("安全规则", StringComparison.Ordinal))
                StatusBarText.Text = "聊天消息已拦截，详情见安全记录。";
            return WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestTitle(result) : result;
        }
        catch (TokenBudgetExceededException) { return "模型今日额度不足，请在邮箱助手查看 Token 用量。"; }
        catch (ChatModelOutputException ex)
        {
            StatusBarText.Text = ex.Message + "详情见 Token 用量中的聊天待办。";
            return ex.Message + "请在邮箱助手的 Token 用量中查看。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _lifetimeCts.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return "识别超时，请稍后重新发送。"; }
        catch
        {
            if (!settings.Model.IsEnabled()) return "请先在邮箱助手的模型接入中启用模型。";
            StatusBarText.Text = "聊天待办处理失败，请检查模型连接及本机待办存储。";
            return "处理暂未完成，请在邮箱助手检查模型及本机待办记录。";
        }
    }, DispatcherPriority.Normal, ct).Task.Unwrap();

    private async Task CheckChatRemindersAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_checkingChatReminders || _tray is null || !_localTasks.Any(x => ChatTaskInbox.NeedsReminder(x, now))) return;
        _checkingChatReminders = true;
        try
        {
            var dueIds = new HashSet<string>(StringComparer.Ordinal);
            await _todoStore.MutateAsync(tasks =>
            {
                foreach (var task in tasks.Where(x => ChatTaskInbox.NeedsReminder(x, now)))
                {
                    task.ReminderShown = true;
                    dueIds.Add(task.Id);
                }
            });
            if (_lifetimeCts.IsCancellationRequested || dueIds.Count == 0) return;
            foreach (var task in _localTasks.Where(x => dueIds.Contains(x.Id) && ChatTaskInbox.NeedsReminder(x, now))) task.ReminderShown = true;
            StatusBarText.Text = $"有 {dueIds.Count} 项聊天待办已到提醒时间，请打开待办查看。";
            _tray?.ShowBalloonTip(7000, "邮箱助手 · 待办提醒", $"有 {dueIds.Count} 项待办到了提醒时间。", System.Windows.Forms.ToolTipIcon.Info);
        }
        catch { if (!_lifetimeCts.IsCancellationRequested) StatusBarText.Text = "待办提醒记录读取或保存失败，请检查本机存储。"; }
        finally { _checkingChatReminders = false; }
    }
}
