using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App;

public sealed record TodoEditRequest(string Id,DateTimeOffset Version,string Title,string Notes,DateTime? DueDate,string Priority,bool Cloud,DateTimeOffset? ReminderAt);
public sealed record TodoOperation(string Id,string Operation);
public partial class TodoManagementView : UserControl
{
    public event EventHandler<string>? CreateRequested;
    public event EventHandler<TodoEditRequest>? SaveRequested;
    public event EventHandler<TodoOperation>? OperationRequested;
    public event EventHandler? SyncRequested;
    public event EventHandler<string>? QueryChanged;
    private List<LocalTodoTask> _tasks=[];
    private LocalTodoTask? _selected;
    private TodoWorkspaceMode _mode;
    private string _listName="";
    private bool _loading;
    public bool Dirty {get;private set;}
    public string ActiveFilter {get;private set;}="open";
    public string SearchQuery => TaskSearchBox.Text;
    private readonly record struct RenderState(string Id, string Title, string Notes, DateTime? DueDate, string Priority,
        DateTimeOffset UpdatedAt, DateTimeOffset? DeletedAt, string State, string Sync, string Source, DateTimeOffset Created,
        bool Cloud, string? RemoteId, string? ReportKey, string? ReportPath, string? HtmlPath, string? Html,
        string ReportError, bool Conflict, bool Uncertain, string? ChatChannel, DateTimeOffset? Reminder, bool ReminderShown);
    private RenderState[] _renderState = [];
    private DateTime _renderDate;
    public TodoManagementView() {InitializeComponent();Dirty=false;}
    public void Refresh(IEnumerable<LocalTodoTask> tasks,TodoWorkspaceMode mode,string listName,string? selectedId=null,bool forceEditor=false)
    {
        var sameMode = _mode == mode && _listName == listName;
        _mode=mode; _listName=listName; _tasks=tasks.ToList();
        foreach(var task in _tasks)task.CloudPaused=mode==TodoWorkspaceMode.LocalOnly;
        var today = Services.WorkSummaryService.Now.Date;
        bool unchanged = sameMode && selectedId is null && !forceEditor && _renderDate == today && _renderState.Length == _tasks.Count;
        if (_renderState.Length != _tasks.Count) _renderState = new RenderState[_tasks.Count];
        for (var i = 0; i < _tasks.Count; i++)
        {
            var x = _tasks[i];
            // Compare raw dates. Formatting every invisible row defeats list virtualization.
            var current = new RenderState(x.Id,x.Title,x.Notes,x.DueDate,x.Priority,x.UpdatedAt,x.DeletedAt,
                x.StateLabel,x.SyncLabel,x.SourceLabel,x.CreatedAt,x.CloudEnabled,x.RemoteId,x.ReportKey,x.ReportFilePath,
                x.ReportHtmlPath,x.ReportHtmlContent,x.ReportFileError,x.ConflictCopy is not null,x.CreateUncertain,x.ChatChannel,x.ReminderAt,x.ReminderShown);
            if (_renderState[i] == current) continue;
            _renderState[i] = current;
            unchanged = false;
        }
        if (unchanged) return;
        _renderDate = today;
        ModeCaption.Text=mode==TodoWorkspaceMode.LocalOnly?"仅本机 · 待办加密保存在当前 Windows 账户":"Microsoft 双向同步 · 清单："+listName;
        CloudSyncButton.Visibility=mode==TodoWorkspaceMode.Microsoft?Visibility.Visible:Visibility.Collapsed;
        ShareBox.Visibility=mode==TodoWorkspaceMode.Microsoft?Visibility.Visible:Visibility.Collapsed;
        QuickEntryHint.Text=mode==TodoWorkspaceMode.LocalOnly?"按 Enter 快速添加 · 仅本机存储，不推送微软":"按 Enter 快速添加 · 新任务默认双向同步，可在详情中关闭单项同步";
        Render(selectedId??_selected?.Id,forceEditor);
    }
    public void SelectTask(string id) { if(!CanLeave())return; Dirty=false; ActiveFilter=_tasks.Any(x=>x.Id==id&&x.ReportKey is not null)?"reports":"all";TaskSearchBox.Clear(); Render(id,true); }
    public void SetFilter(string filter) { if(!CanLeave())return; ActiveFilter=filter; Render(null,true); }
    public void PrepareForCreatedTask(){Dirty=false;ActiveFilter="open";_loading=true;TaskSearchBox.Clear();_loading=false;}
    public void SetSearch(string query){if(TaskSearchBox.Text!=query)TaskSearchBox.Text=query;}
    private void Render(string? selectedId,bool force)
    {
        var reports=ActiveFilter=="reports";
        WorkspaceTitle.Text=reports?"工作总结":"待办";
        ModeCaption.Text=reports?"本机 HTML + Markdown · 支持预览、复制与导出":_mode==TodoWorkspaceMode.LocalOnly?"仅本机 · 待办加密保存在当前 Windows 账户":"Microsoft 双向同步 · 清单："+_listName;
        QuickEntryRow.Visibility=QuickEntryHint.Visibility=reports?Visibility.Collapsed:Visibility.Visible;
        CloudSyncButton.Visibility=!reports&&_mode==TodoWorkspaceMode.Microsoft?Visibility.Visible:Visibility.Collapsed;
        var query=TaskSearchBox.Text.Trim();
        var today = Services.WorkSummaryService.Now.Date;
        var visible=_tasks.Where(x=>ActiveFilter=="trash"?x.DeletedAt is not null:x.DeletedAt is null && (ActiveFilter switch {
            "reports"=>x.ReportKey is not null,"completed"=>x.ReportKey is null&&x.IsCompleted,"today"=>x.ReportKey is null&&!x.IsCompleted&&x.DueDate?.Date==today,
            "open"=>x.ReportKey is null&&!x.IsCompleted,_=>x.ReportKey is null})).Where(x=>string.IsNullOrEmpty(query)||(x.Title+"\n"+x.Notes).Contains(query,StringComparison.OrdinalIgnoreCase))
            .OrderBy(x=>x.IsCompleted).ThenBy(x=>x.DueDate??DateTime.MaxValue).ThenByDescending(x=>x.CreatedAt).ToList();
        _loading=true; TaskList.ItemsSource=visible; TaskList.SelectedItem=visible.FirstOrDefault(x=>x.Id==selectedId)??visible.FirstOrDefault(); _loading=false;
        ListCount.Text=$"{visible.Count} "+(ActiveFilter=="reports"?"份总结":"项任务"); EmptyText.Visibility=visible.Count==0?Visibility.Visible:Visibility.Collapsed;
        EmptyText.Text=!string.IsNullOrEmpty(query)?"没有找到匹配的待办。\n尝试其他关键词，或清空搜索。":ActiveFilter switch
        {
            "completed"=>"还没有已完成的待办。\n完成一项任务后，会在这里保留记录。",
            "trash"=>"最近删除为空。\n移除的任务会保留在这里，方便恢复。",
            "reports"=>"还没有工作总结。\n在设置中启用周期总结，或选择立即生成。",
            "today"=>"今天没有到期的待办。\n可在全部任务中安排下一步工作。",
            _=>"这里还没有待办。\n添加第一项，或从邮件批准一个行动项。"
        };
        foreach (var button in FilterBar.Children.OfType<Button>())
        {
            if (button.Tag?.ToString() == ActiveFilter) button.SetResourceReference(Button.BackgroundProperty, "AccentSubtleBrush");
            else button.Background = System.Windows.Media.Brushes.Transparent;
        }
        var current=TaskList.SelectedItem as LocalTodoTask;
        if(force||_selected is null||!Dirty) LoadEditor(current);
    }
    private void LoadEditor(LocalTodoTask? task)
    {
        _loading=true; _selected=task; Editor.IsEnabled=task is not null;
        TitleBox.Text=task?.Title??""; NotesBox.Text=task?.Notes??""; DateBox.SelectedDate=task?.DueDate;
        TaskPriorityBox.SelectedIndex=task?.Priority switch {"低"=>0,"高"=>2,_=>1}; ShareBox.IsChecked=task?.CloudEnabled==true;
        var deleted=task?.DeletedAt is not null;
        var report=task?.ReportKey is not null;
        ReminderEditor.Visibility = task?.ChatChannel is not null && !deleted ? Visibility.Visible : Visibility.Collapsed;
        ReminderTimeBox.Text = task?.ReminderAt is { } reminder ? TimeZoneInfo.ConvertTime(reminder, Services.WorkSummaryService.WorkTimeZone).ToString("HH:mm", CultureInfo.InvariantCulture) : "";
        TaskDetailPanel.Visibility=report&&!deleted?Visibility.Collapsed:Visibility.Visible;
        ReportPreview.Visibility=report&&!deleted?Visibility.Visible:Visibility.Collapsed;
        if(report&&!deleted)ReportPreview.ShowReport(task!);
        TitleBox.IsReadOnly=deleted||report;NotesBox.IsReadOnly=deleted||report;DateBox.IsEnabled=!deleted&&!report;TaskPriorityBox.IsEnabled=!deleted&&!report;
        SaveTaskButton.IsEnabled=!deleted&&!report; CompleteTaskButton.IsEnabled=!deleted; DeleteTaskButton.Visibility=deleted?Visibility.Collapsed:Visibility.Visible; RestoreTaskButton.Visibility=deleted?Visibility.Visible:Visibility.Collapsed;
        ShareBox.IsEnabled=!deleted&&task?.ReportKey is null;
        CompleteTaskButton.Content=task?.IsCompleted==true?"恢复待完成":"标记完成";
        SyncDetail.Text=task is null?"选择任务后查看详情。":task.StateLabel+" · "+task.SyncLabel+(string.IsNullOrEmpty(task.SyncError)?"":"\n"+task.SyncError);
        if(task is {CloudEnabled:false,RemoteId:not null})SyncDetail.Text+="\n此项已停止同步；微软原有副本不会因此删除。";
        if(report)SyncDetail.Text+="\n按周期生成 HTML + Markdown，仅本机保存。";
        if (task?.ReminderAt is { } at)
            SyncDetail.Text += $"\nWindows 提醒 {TimeZoneInfo.ConvertTime(at, Services.WorkSummaryService.WorkTimeZone):MM-dd HH:mm}（北京时间）" + (task.ReminderShown ? " · 已触发" : "");
        ConflictActions.Visibility=task?.ConflictCopy is not null?Visibility.Visible:Visibility.Collapsed;
        RetryCreateButton.Visibility=task?.CreateUncertain==true&&task.DeletedAt is null?Visibility.Visible:Visibility.Collapsed;
        Dirty=false; _loading=false;
    }
    private bool CanLeave()=>!Dirty||MessageBox.Show(Window.GetWindow(this),"放弃尚未保存的修改？","待办",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
    private void TaskList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    { if(_loading)return; if(!CanLeave()){_loading=true;TaskList.SelectedItem=_tasks.FirstOrDefault(x=>x.Id==_selected?.Id);_loading=false;return;} LoadEditor(TaskList.SelectedItem as LocalTodoTask); }
    private void Filter_Click(object sender,RoutedEventArgs e) { if(sender is Button{Tag:string filter}) SetFilter(filter); }
    private void Search_Changed(object sender,TextChangedEventArgs e) { if(TaskList is not null&&!_loading){QueryChanged?.Invoke(this,TaskSearchBox.Text);if(Dirty){TaskMessage.Text="请先保存修改或重新载入，再搜索其他任务。";return;}Render(_selected?.Id,false);} }
    private void Create_Click(object sender,RoutedEventArgs e) { if(!CanLeave())return; var title=QuickTitleBox.Text.Trim(); if(title.Length is 0 or >512){TaskMessage.Text="标题应为 1 至 512 个字符。";return;} CreateRequested?.Invoke(this,title); }
    private void QuickTitle_KeyDown(object sender,KeyEventArgs e) {if(e.Key==Key.Enter){Create_Click(sender,e);e.Handled=true;}}
    public void ClearQuickEntry()=>QuickTitleBox.Clear();
    private void Save_Click(object sender,RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (string.IsNullOrWhiteSpace(TitleBox.Text) || TitleBox.Text.Length > 512 || NotesBox.Text.Length > 30000)
        { TaskMessage.Text = "请填写有效标题，备注不超过 30000 字符。"; return; }
        DateTimeOffset? reminder = null;
        if (_selected.ChatChannel is not null && ReminderTimeBox.Text.Trim() is { Length: > 0 } input)
        {
            if (DateBox.SelectedDate is not { } date || !TimeOnly.TryParseExact(input, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) || date.Year < 1900)
            { TaskMessage.Text = "请选择截止日期，并以 HH:mm 填写提醒时间，例如 09:00。"; return; }
            var when = date.Date.Add(time.ToTimeSpan());
            reminder = new DateTimeOffset(when, Services.WorkSummaryService.WorkTimeZone.GetUtcOffset(when));
            if (reminder != _selected.ReminderAt && reminder <= DateTimeOffset.Now)
            { TaskMessage.Text = "新的提醒时间需要晚于当前时间。"; return; }
        }
        SaveRequested?.Invoke(this, new(_selected.Id, _selected.UpdatedAt, TitleBox.Text.Trim(), NotesBox.Text, DateBox.SelectedDate,
            (TaskPriorityBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "中", _mode == TodoWorkspaceMode.Microsoft && ShareBox.IsChecked == true, reminder));
    }
    private void Op(string operation,string? id=null){if(Dirty){TaskMessage.Text="请先保存修改或重新载入，再执行此操作。";return;}var key=id??_selected?.Id;if(key is not null)OperationRequested?.Invoke(this,new(key,operation));}
    private void Toggle_Click(object sender,RoutedEventArgs e){if(sender is Button{Tag:LocalTodoTask task})Op("toggle",task.Id);e.Handled=true;}
    private void Complete_Click(object sender,RoutedEventArgs e)=>Op("toggle");
    private void Delete_Click(object sender,RoutedEventArgs e)=>Op("delete");
    private void Restore_Click(object sender,RoutedEventArgs e)=>Op("restore");
    private void Resolve_Click(object sender,RoutedEventArgs e){if(sender is Button{Tag:string choice})Op(choice);}
    private void RetryCreate_Click(object sender,RoutedEventArgs e)=>Op("retry-create");
    private void Reload_Click(object sender,RoutedEventArgs e){if(CanLeave())LoadEditor(TaskList.SelectedItem as LocalTodoTask);}
    private void Sync_Click(object sender,RoutedEventArgs e)=>SyncRequested?.Invoke(this,EventArgs.Empty);
    private void Edit_Changed(object sender,TextChangedEventArgs e){if(!_loading&&_selected is not null)Dirty=true;}
    private void Date_Changed(object? sender,SelectionChangedEventArgs e){if(!_loading&&_selected is not null)Dirty=true;}
    private void Priority_Changed(object sender,SelectionChangedEventArgs e){if(!_loading&&_selected is not null)Dirty=true;}
    private void Share_Changed(object sender,RoutedEventArgs e){if(!_loading&&_selected is not null)Dirty=true;}
    private void ClearDate_Click(object sender,RoutedEventArgs e){if(DateBox.IsEnabled){DateBox.SelectedDate=null;ReminderTimeBox.Clear();}}
}
