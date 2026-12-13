using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed record WorkCalendarDay(DateTime Date, bool InMonth, bool IsToday, bool IsSelected, bool CanTab, int Pending, int Completed)
{
    public bool HasTasks => Pending + Completed > 0;
    public string Description => $"{Date:yyyy年M月d日 dddd}，{Pending} 项待处理，{Completed} 项已完成" + (IsToday ? "，今天" : "");
}

public static class WorkCalendarService
{
    public static IReadOnlyList<WorkCalendarDay> BuildMonth(DateTime month, DateTime? selected, DateTime today, IEnumerable<ActionItem> tasks)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        var start = first.AddDays(-((int)first.DayOfWeek + 6) % 7);
        var tabDate = selected.HasValue && selected.Value.Year == first.Year && selected.Value.Month == first.Month
            ? selected.Value.Date : today.Year == first.Year && today.Month == first.Month ? today.Date : first;
        var byDate = tasks.Where(task => !task.IsDemo && task.DueDate.HasValue && task.Status is
            ActionItemStatus.NeedsReview or ActionItemStatus.Synced or ActionItemStatus.LocalPending or ActionItemStatus.Completed)
            .ToLookup(task => task.DueDate!.Value.Date);

        return Enumerable.Range(0, 42).Select(offset =>
        {
            var date = start.AddDays(offset);
            var items = byDate[date];
            var completed = items.Count(item => item.Status == ActionItemStatus.Completed);
            return new WorkCalendarDay(date, date.Month == first.Month, date == today.Date, date == selected?.Date, date == tabDate,
                items.Count() - completed, completed);
        }).ToArray();
    }

    public static IReadOnlyList<ActionItem> FilterTasks(IEnumerable<ActionItem> tasks, string filter, DateTime date)
        => filter == "day" ? TasksOn(tasks,date) : tasks.Where(x => !x.IsDemo && (filter switch {
            "review" => x.Status == ActionItemStatus.NeedsReview, "pending" => x.Status is ActionItemStatus.Synced or ActionItemStatus.LocalPending,
            "completed" => x.Status == ActionItemStatus.Completed,
            "today" => x.DueDate?.Date == WorkSummaryService.Now.Date && x.Status is ActionItemStatus.NeedsReview or ActionItemStatus.Synced or ActionItemStatus.LocalPending,
            "all" => x.Status is ActionItemStatus.NeedsReview or ActionItemStatus.Synced or ActionItemStatus.LocalPending or ActionItemStatus.Completed, _ => false }))
            .OrderBy(x=>x.Status==ActionItemStatus.Completed).ThenBy(x=>x.DueDate ?? DateTime.MaxValue).ToList();
    public static IReadOnlyList<ActionItem> TasksOn(IEnumerable<ActionItem> tasks, DateTime date)
        => tasks.Where(x => !x.IsDemo && x.DueDate?.Date == date.Date
            && x.Status is ActionItemStatus.NeedsReview or ActionItemStatus.Synced or ActionItemStatus.LocalPending or ActionItemStatus.Completed)
            .OrderBy(x => x.Status == ActionItemStatus.Completed).ThenBy(x => x.Priority != "高").ToList();

}
