using System.Windows;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private readonly LocalTodoStore _todoStore;
    private readonly LocalTodoSync _localSync;
    private List<LocalTodoTask> _localTasks=[];
    private bool _showingTasks;
    private bool _changingNavigationSearch;
    private void SetNavigationSearch(string text)
    {
        _changingNavigationSearch=true;
        try { SearchBox.Text=text; }
        finally { _changingNavigationSearch=false; }
    }
    private CancellationTokenSource _cloudModeCts=new();
    private string _cloudConfigurationKey="";
    private string _authorizationClientId="";
    private string _todoAccountName="";
    private bool _changingTaskMode;
    private void InitializeTaskExperience()
    {
        TaskCenter.QueryChanged+=(_,query)=>{if(_showingTasks&&SearchBox.Text!=query)SearchBox.Text=query;};
        TaskCenter.CreateRequested+=async (_,title)=>await TaskUiAsync(async()=>
        {
            var cloud=_settings.TaskMode==TodoWorkspaceMode.Microsoft;
            var task=new LocalTodoTask{IsTest=WorkspaceProfile.IsDemonstration,Title=title,CloudEnabled=cloud,NeedsPush=cloud}; await _todoStore.SaveAsync(task);
            TaskCenter.ClearQuickEntry();TaskCenter.PrepareForCreatedTask(); await ReloadTasksAsync(task.Id,true); TaskCenter.TaskMessage.Text="已保存到本机。";
            await PushWhenAllowedAsync();
        });
        TaskCenter.SaveRequested+=async (_,edit)=>await TaskUiAsync(async()=>
        {
            await _todoStore.MutateAsync(tasks=>
            {
                var task=tasks.Single(x=>x.Id==edit.Id);
                if(task.UpdatedAt!=edit.Version)throw new InvalidOperationException("任务已在后台更新，请重新载入后再编辑。");
                if(task.DeletedAt is not null)throw new InvalidOperationException("请先恢复这项任务。");
                if(task.ReportKey is not null)throw new InvalidOperationException("工作总结自动生成，请在设置中调整总结周期。");
                task.Title=edit.Title;task.Notes=edit.Notes;task.DueDate=edit.DueDate;task.Priority=edit.Priority;
                if (task.ChatChannel is not null && task.ReminderAt != edit.ReminderAt)
                {
                    task.ReminderAt = edit.ReminderAt;
                    task.ReminderShown = false;
                }
                if(_settings.TaskMode==TodoWorkspaceMode.Microsoft)
                {
                    if(edit.Cloud&&!task.CloudEnabled)task.PrepareCloudRecreate();
                    task.CloudEnabled=edit.Cloud&&task.ReportKey is null;
                }
                task.NeedsPush=task.CloudEnabled;task.UpdatedAt=DateTimeOffset.UtcNow;
                if(!task.CloudEnabled){task.SyncError="";task.ConflictCopy=null;}
            });
            await ReloadTasksAsync(edit.Id,true);TaskCenter.TaskMessage.Text="已保存到本机。";
            await PushWhenAllowedAsync();
        });
        TaskCenter.OperationRequested+=async (_,op)=>await TaskUiAsync(async()=>
        {
            var item=(await _todoStore.ReadAsync()).Single(x=>x.Id==op.Id);
            if(item.ReportKey is not null&&op.Operation=="toggle")throw new InvalidOperationException("工作总结是文档，无需标记完成。");
            if(item.DeletedAt is not null&&op.Operation=="toggle")throw new InvalidOperationException("请先恢复这项任务，再更改完成状态。");
            if(op.Operation=="delete")
            {
                var cloud=_settings.TaskMode==TodoWorkspaceMode.Microsoft&&item.CloudEnabled;
                if(MessageBox.Show(this,cloud?"任务将移到最近删除，并删除对应的微软副本。恢复时先保留在本机。":"任务将移到最近删除，可随时恢复。","移除待办",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
            }
            if(op.Operation=="retry-create"&&MessageBox.Show(this,"请先确认微软清单中没有此任务。再次创建可能产生重复，是否继续？","重新创建确认",MessageBoxButton.OKCancel,MessageBoxImage.Warning)!=MessageBoxResult.OK)return;
            await _todoStore.MutateAsync(tasks=>
            {
                var task=tasks.Single(x=>x.Id==op.Id);
                switch(op.Operation)
                {
                    case "toggle": task.CompletedAt=task.IsCompleted?null:DateTimeOffset.UtcNow;task.NeedsPush=task.CloudEnabled;break;
                    case "delete": task.DeletedAt=DateTimeOffset.UtcNow;task.NeedsPush=task.CloudEnabled&&_settings.TaskMode==TodoWorkspaceMode.Microsoft;if(_settings.TaskMode==TodoWorkspaceMode.LocalOnly)task.CloudEnabled=false;break;
                    case "restore": task.DeletedAt=null;task.NeedsPush=task.CloudEnabled;break;
                    case "remote" when task.ConflictCopy is not null: LocalTodoSync.ApplyRemote(task,task.ConflictCopy);task.DeletedAt=null;task.NeedsPush=false;task.SyncError="";break;
                    case "local" when task.ConflictCopy is not null: task.RemoteFingerprint=task.ConflictCopy.Fingerprint;task.ConflictCopy=null;task.SyncError="";task.NeedsPush=true;break;
                    case "retry-create": task.CreateUncertain=false;task.SyncError="";task.NeedsPush=true;break;
                }
                task.UpdatedAt=DateTimeOffset.UtcNow;
            });
            await ReloadTasksAsync(op.Id,true);await PushWhenAllowedAsync();
        });
        TaskCenter.SyncRequested+=async (_,_)=>await TaskUiAsync(async()=>{if(!_todoAuthorized){TaskCenter.TaskMessage.Text="请在设置 → 待办与同步中配置并授权。";return;}await SyncTodoStatusesCoreAsync(false);TaskCenter.TaskMessage.Text="同步检查已完成。未完成的修改会保留在本机。";});
        TaskCenter.Refresh(_localTasks,_settings.TaskMode,_settings.Todo.ListName);
        Closed+=(_,_)=>{_cloudModeCts.Cancel();_cloudModeCts.Dispose();};
    }
    private async Task TaskUiAsync(Func<Task> work)
    {try{await work();}catch(Exception ex){TaskCenter.TaskMessage.Text="操作未完成："+ex.Message;}}
    private async Task PushWhenAllowedAsync()
    {
        if(_diagnosticMode||_settings.TaskMode!=TodoWorkspaceMode.Microsoft||!_todoAuthorized)return;
        try{await SyncTodoStatusesCoreAsync(false);}catch(Exception ex){TaskCenter.TaskMessage.Text="本机修改已保留，微软同步待检查："+ex.Message;}
    }
    private async Task ReloadTasksAsync(string? selectedId=null,bool forceEditor=false)
    {
        _localTasks=await _todoStore.ReadAsync();
        TaskCenter.Refresh(_localTasks,_settings.TaskMode,_settings.Todo.ListName,selectedId,forceEditor);
        foreach(var mail in _items.Where(x=>!x.IsDemo))
        {
            var task=_localTasks.FirstOrDefault(x=>x.SourceMessageId==mail.MessageId);
            if(task is null)continue;
            var status=task.DeletedAt is not null?ActionItemStatus.Ignored:task.IsCompleted?ActionItemStatus.Completed:task.CloudEnabled&&task.RemoteId is not null?ActionItemStatus.Synced:ActionItemStatus.LocalPending;
            var changed=mail.Status!=status||mail.TodoTaskId!=task.RemoteId||mail.SuggestedTitle!=task.Title||mail.DueDate!=task.DueDate||mail.Priority!=task.Priority;
            mail.Status=status;mail.TodoTaskId=task.RemoteId;mail.TodoListId=task.RemoteListId;
            mail.SuggestedTitle=task.Title;mail.DueDate=task.DueDate;mail.Priority=task.Priority;
            if(changed&&!_diagnosticMode)await _historyStore.UpsertAsync(mail);
        }
        if(_showingWorkDashboard)WorkDashboard.Refresh(DashboardItems());
        if(MailList.SelectedItem is ActionItem)MailList_SelectionChanged(MailList,null!);
    }
    private List<ActionItem> DashboardItems()
    {
        var rows = new List<ActionItem>(_localTasks.Count);
        foreach (var item in _items)
            if (item.Status == ActionItemStatus.NeedsReview && !item.IsDemo) rows.Add(item);
        foreach (var task in _localTasks)
        {
            if (task.DeletedAt is not null || task.ReportKey is not null) continue;
            rows.Add(WorkDashboard.ProjectTask(task, rows.Count));
        }
        return rows;
    }
    private void TasksView_Click(object sender,RoutedEventArgs e)
    {
        _showingTasks=true;_showingDashboard=false;_showingWorkDashboard=false;_showingFilterRules=false;
        SearchPlaceholder.Text="搜索待办标题或备注";SearchBox.ToolTip=SearchPlaceholder.Text;SetNavigationSearch(TaskCenter.SearchQuery);
        DashboardWorkspace.Visibility=Visibility.Collapsed;WorkDashboardWorkspace.Visibility=Visibility.Collapsed;FilterRulesWorkspace.Visibility=Visibility.Collapsed;SettingsOverlay.Visibility=Visibility.Collapsed;
        TaskWorkspace.Visibility=Visibility.Visible;
        foreach(var button in new[]{WorkDashboardButton,DashboardButton,InboxViewButton,SyncedViewButton,FilteredViewButton,IgnoredViewButton,FilterRulesButton})SetNavigationState(button,false);
        SetNavigationState(TasksButton,true);TaskCenter.Refresh(_localTasks,_settings.TaskMode,_settings.Todo.ListName);UiMotion.SwitchPage(TaskCenter);
        _ = RefreshTodoStatusesAutomaticallyAsync();
    }
    private void HideTasks(){if(_showingTasks){_showingTasks=false;SetNavigationSearch("");}SearchPlaceholder.Text="搜索邮件、发件人或任务";SearchBox.ToolTip=SearchPlaceholder.Text;TaskWorkspace.Visibility=Visibility.Collapsed;SetNavigationState(TasksButton,false);}
    private void UpdateTaskMode()
    {
        var key=$"{_settings.TaskMode}|{_settings.Todo.ClientId}|{_settings.Todo.ListName}";
        if(key!=_cloudConfigurationKey)
        {
            _cloudModeCts.Cancel();_cloudConfigurationKey=key;_todoStatusTimer.Stop();_lastTodoStatusCheck=DateTimeOffset.MinValue;
        }
        if(_authorizationClientId!=_settings.Todo.ClientId)
        {
            _authorizationClientId=_settings.Todo.ClientId;_todoAuthorized=false;_todoAccountName="";
        }
        if(_settings.TaskMode==TodoWorkspaceMode.LocalOnly)
        {
            _cloudModeCts.Cancel();_todoStatusTimer.Stop();
        }
        else if(_cloudModeCts.IsCancellationRequested)_cloudModeCts=new CancellationTokenSource();
        TaskCenter.Refresh(_localTasks,_settings.TaskMode,_settings.Todo.ListName);
        MailCloudSyncButton.Visibility=_settings.TaskMode==TodoWorkspaceMode.LocalOnly?Visibility.Collapsed:Visibility.Visible;
        AuthorizeTodoButton.Visibility=MailCloudSyncButton.Visibility;
        WorkDashboard.SetMode(_settings.TaskMode);
        RefreshTaskModeAppearance();
        if(!_diagnosticMode)ConfigureTodoStatusPolling();
    }
    private void RefreshTaskModeAppearance()
    {
        var local=_settings.TaskMode==TodoWorkspaceMode.LocalOnly;
        TodoStatusText.Text=local?"仅本机 · 不推送":_todoAuthorized?"双向同步 · 已授权":"双向同步 · 待授权";
        SetConnectionStatusBrush(TodoStatusText, TodoStatusDot, local || _todoAuthorized ? "AccentBrush" : "WarningBrush");
        TodoStatusPanel.ToolTip=local?"仅本机存储。微软后台上传和回写已关闭，已保存的登录不会被删除。点击修改模式。":"本机与微软双向同步。仅共享任务参与；点击查看模式与授权。";
        TodoAuthorizationText.Text=_todoAuthorized?$"已授权：{_todoAccountName}\n"+(local?"同步已关闭，授权仍然保留。":"同步已开启，仅同步目标清单。"):"尚未授权；授权不会改变待办模式。";
        TaskModeSummaryText.Text=local?"当前：仅本机存储。微软后台同步已关闭，无需退出账号。":_todoAuthorized?"当前：本机 + Microsoft To Do。每 30 秒检查两端变化；新任务默认推送，可逐项关闭。":"当前：本机 + Microsoft To Do。等待微软授权，待办会先保存在本机，不会丢失。";
        foreach(var pair in new[]{(LocalModeButton,local),(MicrosoftModeButton,!local)})
        {
            pair.Item1.SetResourceReference(System.Windows.Controls.Button.BackgroundProperty, pair.Item2 ? "AccentSubtleBrush" : "SurfaceBrush");
            pair.Item1.SetResourceReference(System.Windows.Controls.Button.BorderBrushProperty, pair.Item2 ? "AccentBrush" : "LineBrush");
            System.Windows.Automation.AutomationProperties.SetItemStatus(pair.Item1,pair.Item2?"已选中":"未选中");
        }
        LocalModeCheck.Visibility=local?Visibility.Visible:Visibility.Hidden;
        MicrosoftModeCheck.Visibility=local?Visibility.Hidden:Visibility.Visible;
        ShareExistingButton.IsEnabled=!local;
        if(MailList.SelectedItem is ActionItem{Status:ActionItemStatus.NeedsReview})SyncButton.Content=local?"加入本机待办":"加入待办并同步";
        UpdatePolicySummary();
    }
    private void OpenSyncPolicy_Click(object sender,RoutedEventArgs e)
    {
        SettingsOverlay.Visibility=Visibility.Visible;
        SettingsCategory_Click(new System.Windows.Controls.Button{Tag="AutomationSettings"},e);
        AutomationSettings.ScrollToHome();RefreshTaskModeAppearance();
    }
    private void OpenTodoAuthorization_Click(object sender,RoutedEventArgs e)
    {
        SettingsOverlay.Visibility=Visibility.Visible;
        SettingsCategory_Click(new System.Windows.Controls.Button{Tag="AutomationSettings"},e);
        TodoClientIdBox.BringIntoView();
    }
    private async void TaskMode_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not System.Windows.Controls.Button{Tag:string mode}||!Enum.TryParse<TodoWorkspaceMode>(mode,out var selected))return;
        try{await SetTaskModeAsync(selected);}catch(Exception ex){TaskModeMessage.Text="模式保存未完成："+ex.Message;}
    }
    private async Task SetTaskModeAsync(TodoWorkspaceMode mode)
    {
        if(_changingTaskMode||mode==_settings.TaskMode)return;
        _changingTaskMode=true;LocalModeButton.IsEnabled=MicrosoftModeButton.IsEnabled=false;
        try
        {
            // Save only the mode, never unrelated drafts. Stopping is fail-closed even on a disk error.
            var updated=System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(_settings))!;
            updated.TaskMode=mode;
            if(mode==TodoWorkspaceMode.LocalOnly){_settings.TaskMode=mode;UpdateTaskMode();}
            if(!_diagnosticMode)await _settingsStore.SaveAsync(updated);
            _settings=updated;UpdateTaskMode();
            TaskModeMessage.Text=mode==TodoWorkspaceMode.LocalOnly?"已保存。停止微软后台同步；本机记录和微软原有副本均保留。":"已保存。新待办默认双向同步；已有的独立本机待办不会批量上传。";
            if(!_diagnosticMode&&mode==TodoWorkspaceMode.Microsoft)await RestoreTodoAuthorizationStateAsync();
        }
        finally{_changingTaskMode=false;LocalModeButton.IsEnabled=MicrosoftModeButton.IsEnabled=true;}
    }
    private async void ShareExistingTasks_Click(object sender,RoutedEventArgs e)
    {
        if(_settings.TaskMode!=TodoWorkspaceMode.Microsoft)return;
        try
        {
            var count=(await _todoStore.ReadAsync()).Count(LocalTodoStore.CanSharePending);
            if(count==0){TaskModeMessage.Text="没有未共享的待完成任务。已完成、最近删除和工作总结不会批量上传。";return;}
            if(MessageBox.Show(this,$"将 {count} 项尚未共享的待完成任务加入微软同步。\n不包含已完成、最近删除和工作总结。\n确认这些内容适合上传到 Microsoft To Do？","推送已有待办",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
            if(_settings.TaskMode!=TodoWorkspaceMode.Microsoft)return;
            await _todoStore.EnablePendingCloudAsync();await ReloadTasksAsync();await PushWhenAllowedAsync();
            TaskModeMessage.Text="已加入同步队列。授权有效且联网时会推送，原有本机记录继续保留。";
        }
        catch(Exception ex){TaskModeMessage.Text="操作未完成："+ex.Message;}
    }
    private async Task AddMailToTasksAsync(ActionItem item,bool cloud)
    {
        await DemandSafeMailAsync(item);
        await _todoStore.MutateAsync(tasks=>{if(!tasks.Any(x=>x.SourceMessageId==item.MessageId))tasks.Add(LocalTodoStore.FromMail(item,cloud));});
        item.Status=ActionItemStatus.LocalPending;
        if(!_diagnosticMode)await _stateStore.MarkProcessedAsync(item.MessageId,null);
        await ReloadTasksAsync();
    }
    private async Task<int> SynchronizeTaskWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        if((_diagnosticMode&&_diagnosticTodoGateway is null)||_settings.TaskMode!=TodoWorkspaceMode.Microsoft||string.IsNullOrWhiteSpace(_settings.Todo.ClientId))return 0;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token,_cloudModeCts.Token,cancellationToken);timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var settings=_settings;
        var changed=await _localSync.RunAsync(settings.TaskMode,()=>_diagnosticMode?_diagnosticTodoGateway!():new MicrosoftTodoService(settings.Todo.ClientId).TaskGateway(settings.Todo.ListName),timeout.Token);
        await ReloadTasksAsync();return changed;
    }
}
