using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class WorkDashboardView : UserControl
{
    public event EventHandler? RefreshRequested;
    public event EventHandler<ActionItem>? OpenTaskRequested;
    public string ActiveFilter { get; private set; } = "pending";
    public DateTime SelectedDate { get; private set; } = WorkSummaryService.Now.Date;
    private DateTime _displayMonth = WorkSummaryService.Now.Date;
    private IReadOnlyList<ActionItem> _items = [];
    private readonly record struct RowState(string Id, string Title, string Subject, string Summary, DateTime? DueDate, string Priority, ActionItemStatus Status, string? Hold, string Sender, DateTimeOffset Received, bool Test);
    internal ActionItem ProjectTask(LocalTodoTask task, int index)
        => index < _items.Count && task.MatchesDashboardRow(_items[index]) ? _items[index] : task.ToActionItem();

    private static RowState Snapshot(ActionItem x) => new(x.MessageId, x.SuggestedTitle, x.Subject, x.Summary,
        x.DueDate, x.Priority, x.Status, x.SecurityHoldCode, x.Sender, x.ReceivedAt, x.IsTest);

    private bool Unchanged(IReadOnlyList<ActionItem> items)
    {
        if (_renderedRows is null || _renderedRows.Length != items.Count) return false;
        for (int i = 0; i < items.Count; i++)
            if (items[i].IsDemo || Snapshot(items[i]) != _renderedRows[i]) return false;
        return true;
    }
    private RowState[]? _renderedRows;
    private DateTime _renderedDate;
    private long _revision;
    private (DateTime Month, DateTime? Selected, DateTime Today, long Revision)? _calendarState;
    public WorkDashboardView()
    {
        InitializeComponent();
        SetCalendarDensity(false);
        CalendarPanel.SizeChanged += (_, _) => SetCalendarDensity(CalendarPanel.ActualHeight < 385);
        Refresh([]);
    }
    private bool? _compactCalendar;
    private void SetCalendarDensity(bool compact)
    {
        if (_compactCalendar == compact) return;
        _compactCalendar = compact;
        Resources["CalendarDayHeight"] = compact ? 30d : 40d;
        Resources["CalendarCellHeight"] = compact ? 30d : 38d;
        Resources["CalendarDateSize"] = compact ? 24d : 29d;
        Resources["CalendarLabelSize"] = compact ? 12d : 13d;
    }
    public void Refresh(IReadOnlyList<ActionItem> items)
    {
        var today = WorkSummaryService.Now.Date;
        if (_renderedDate == today && Unchanged(items)) return;
        _items = items.Where(x => !x.IsDemo).ToArray();
        _renderedRows = _items.Select(Snapshot).ToArray(); _renderedDate = today; _revision++;
        WorkSubtitle.Text = $"{WorkSummaryService.Now:yyyy年MM月dd日 dddd}";
        ReviewNumber.Text = _items.Count(x => x.Status == ActionItemStatus.NeedsReview).ToString();
        PendingNumber.Text = _items.Count(x => x.Status is ActionItemStatus.Synced or ActionItemStatus.LocalPending).ToString();
        CompletedNumber.Text = _items.Count(x => x.Status == ActionItemStatus.Completed).ToString();
        DueNumber.Text = _items.Count(x => x.DueDate?.Date == today && x.Status is ActionItemStatus.NeedsReview or ActionItemStatus.LocalPending or ActionItemStatus.Synced).ToString();
        RenderTasks();
    }
    public void SelectDate(DateTime date)
    {
        ActiveFilter = "day";
        _displayMonth = SelectedDate = date.Date;
        RenderTasks();
    }
    public void SetMode(TodoWorkspaceMode mode) { RefreshStateButton.Content=mode==TodoWorkspaceMode.LocalOnly?"刷新概览":"同步状态";TaskFootnote.Text=mode==TodoWorkspaceMode.LocalOnly?"点击任务继续处理 · 任务记录保存在本机":"点击任务查看详情 · 关联微软的任务在后台同步"; }
    public void SelectFilter(string filter) { if (filter is not ("day" or "review" or "pending" or "completed" or "today" or "all")) throw new ArgumentOutOfRangeException(nameof(filter)); ActiveFilter = filter; RenderTasks(); }
    private (long Revision, string Filter, DateTime Selected, DateTime Today)? _listState;
    private void RenderTasks()
    {
        var today = WorkSummaryService.Now.Date;
        MonthTitle.Text = _displayMonth.ToString("yyyy年 M月");
        var calendarState = (new DateTime(_displayMonth.Year, _displayMonth.Month, 1), ActiveFilter == "day" ? (DateTime?)SelectedDate : null, today, _revision);
        if (_calendarState != calendarState)
        {
            MonthDays.ItemsSource = WorkCalendarService.BuildMonth(_displayMonth, calendarState.Item2, today, _items);
            _calendarState = calendarState;
        }
        if (_listState == (_revision, ActiveFilter, SelectedDate, today)) return;
        _listState = (_revision, ActiveFilter, SelectedDate, today);
        var tasks = WorkCalendarService.FilterTasks(_items, ActiveFilter, SelectedDate);
        SelectedDateTitle.Text = ActiveFilter switch { "review" => "等待您的确认", "pending" => "接下来要做的事", "completed" => "已经完成的工作", "today" => "今天到期的任务", "all" => "全部工作任务", _ => SelectedDate.ToString("M月d日 dddd") };
        DayCount.Text = ActiveFilter is "all" or "day"
            ? $"{tasks.Count} 项任务 · {tasks.Count(x => x.Status != ActionItemStatus.Completed)} 项待处理"
            : $"共 {tasks.Count} 项";
        DayEmpty.Text = ActiveFilter switch {
            "today" => "今天没有待处理的到期任务", "day" => "这一天没有到期任务", "completed" => "完成的待办将显示在这里",
            "review" => "暂无需要审核的邮件", "pending" => "暂无待完成的任务", _ => "暂无任务" };
        DayTasks.ItemsSource = tasks;
        DayEmpty.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var card in new[] { ReviewCard, PendingCard, CompletedCard, DueCard })
        {
            bool active = card.Tag?.ToString() == ActiveFilter;
            card.SetResourceReference(Button.BackgroundProperty, active ? "AccentSubtleBrush" : "SurfaceBrush");
            card.SetResourceReference(Button.BorderBrushProperty, active ? "AccentBrush" : "SurfaceBrush");
            System.Windows.Automation.AutomationProperties.SetItemStatus(card, active ? "已选中" : "");
        }
    }
    private void SwitchMonth_Click(object sender, RoutedEventArgs e)
    {
        var offset = (sender as Button)?.Tag as string == "previous" ? -1 : 1;
        _displayMonth = new DateTime(_displayMonth.Year, _displayMonth.Month, 1).AddMonths(offset);
        RenderTasks();
    }

    private void Today_Click(object sender, RoutedEventArgs e) => SelectDate(WorkSummaryService.Now.Date);

    private void CalendarDay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkCalendarDay day }) SelectCalendarDay(day.Date);
    }

    private void CalendarDay_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not Button { Tag: WorkCalendarDay day }) return;
        var offset = e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -7, Key.Down => 7, _ => 0 };
        if (offset == 0) return;
        e.Handled = true;
        SelectCalendarDay(day.Date.AddDays(offset));
    }

    private void SelectCalendarDay(DateTime date)
    {
        SelectDate(date);
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!CalendarPanel.IsVisible || ActiveFilter != "day" || SelectedDate != date) return;
            var days = (IReadOnlyList<WorkCalendarDay>)MonthDays.ItemsSource;
            var selected = days.First(day => day.Date == date);
            if (MonthDays.ItemContainerGenerator.ContainerFromItem(selected) is ContentPresenter presenter)
                (presenter.ContentTemplate.FindName("DayButton", presenter) as Button)?.Focus();
        }, DispatcherPriority.Loaded);
    }
    private void Filter_Click(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string filter }) SelectFilter(filter); }
    private void OpenTask_Click(object sender, RoutedEventArgs e) { if (sender is Button { Tag: ActionItem item }) OpenTaskRequested?.Invoke(this,item); }
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);
}
