using System.Text;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed record DailyWorkTask(string Id, string Title, bool Completed, DateTimeOffset? CompletedAt, DateTimeOffset? DueAt);

public enum WorkReportType { Weekly, Monthly, Quarterly, Yearly }

public sealed record WorkReportPeriod(WorkReportType Type, DateOnly Start, DateOnly End, DateOnly GenerateFrom)
{
    public string Name => Type switch
    {
        WorkReportType.Weekly => "周报总结",
        WorkReportType.Monthly => "月报总结",
        WorkReportType.Quarterly => "季度总结",
        _ => "年度总结",
    };
    public string Key => $"{Type}:{Start:yyyy-MM-dd}";
    public string Title => Type switch
    {
        WorkReportType.Weekly => $"{Start:yyyy年MM月dd日}至{End:MM月dd日} 周报总结",
        WorkReportType.Monthly => $"{Start:yyyy年MM月} 月报总结",
        WorkReportType.Quarterly => $"{Start.Year}年第{(Start.Month - 1) / 3 + 1}季度 季度总结",
        _ => $"{Start.Year}年 年度总结",
    };
}

public static class WorkSummaryService
{
    public static string MarkdownText(string value)
    {
        var text = value.Replace("\r", " ").Replace("\n", " ");
        foreach (var c in new[] { "\\", "`", "*", "_", "[", "]", "<", ">", "#", "|" }) text = text.Replace(c, "\\" + c);
        return text;
    }
    public static string BuildMarkdown(WorkReportPeriod period, IReadOnlyList<DailyWorkTask> tasks, DateTime now)
    {
        var completed = tasks.Where(x => x.Completed && x.CompletedAt is not null)
            .Where(x => { var date = TimeZoneInfo.ConvertTime(x.CompletedAt!.Value, WorkTimeZone).DateTime; return date <= now && DateOnly.FromDateTime(date) >= period.Start && DateOnly.FromDateTime(date) <= period.End; }).ToList();
        var pending = tasks.Where(x => !x.Completed).OrderBy(x => x.DueAt ?? DateTimeOffset.MaxValue).ToList();
        var text = new StringBuilder($"# {(WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestTitle(period.Title) : period.Title)}\n\n统计周期：{period.Start:yyyy-MM-dd} 至 {period.End:yyyy-MM-dd}\n\n统计截至：{now:yyyy-MM-dd HH:mm}（北京时间）\n\n本周期已完成 **{completed.Count}** 项，当前待完成 **{pending.Count}** 项。\n\n## 本周期已完成\n\n");
        if (completed.Count == 0) text.AppendLine("本周期暂无完成记录。");
        foreach (var task in completed) text.AppendLine("- [x] " + MarkdownText(task.Title));
        text.AppendLine("\n## 待完成与需要注意\n");
        if (pending.Count == 0) text.AppendLine("暂无待完成事项。");
        foreach (var task in pending)
        {
            var due = task.DueAt is null ? (DateOnly?)null : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(task.DueAt.Value, WorkTimeZone).DateTime);
            var attention = due < DateOnly.FromDateTime(now) ? "已逾期，请优先处理" : due == DateOnly.FromDateTime(now) ? "今日截止" : "待完成";
            text.AppendLine($"- [ ] {MarkdownText(task.Title)}（{attention}" + (due is null ? "）" : $"，截止 {due:yyyy-MM-dd}）"));
        }
        text.AppendLine("\n---\n\n来源：本机待办记录。仅汇总已记录事项，不代表全部实际工作。\n");
        return text.ToString().Replace("\r\n", "\n");
    }
    public static readonly TimeZoneInfo WorkTimeZone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
    public static DateTime Now => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, WorkTimeZone).DateTime;

    public static WorkReportPeriod GetPeriod(WorkReportType type, DateOnly date)
    {
        DateOnly start;
        DateOnly end;
        switch (type)
        {
            case WorkReportType.Weekly:
                start = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
                end = start.AddDays(6);
                return new(type, start, end, start.AddDays(4));
            case WorkReportType.Monthly:
                start = new(date.Year, date.Month, 1);
                end = start.AddMonths(1).AddDays(-1);
                break;
            case WorkReportType.Quarterly:
                start = new(date.Year, (date.Month - 1) / 3 * 3 + 1, 1);
                end = start.AddMonths(3).AddDays(-1);
                break;
            default:
                start = new(date.Year, 1, 1);
                end = new(date.Year, 12, 31);
                break;
        }
        return new(type, start, end, end);
    }

    public static IReadOnlyList<WorkReportPeriod> GetReports(WorkSummarySettings settings, DateTime now, bool force)
    {
        var enabled = new List<WorkReportType>();
        if (settings.WeeklyEnabled) enabled.Add(WorkReportType.Weekly);
        if (settings.MonthlyEnabled) enabled.Add(WorkReportType.Monthly);
        if (settings.QuarterlyEnabled) enabled.Add(WorkReportType.Quarterly);
        if (settings.YearlyEnabled) enabled.Add(WorkReportType.Yearly);
        var date = DateOnly.FromDateTime(now);
        return enabled.Select(type => GetPeriod(type, date))
            .Where(period => force || now >= period.GenerateFrom.ToDateTime(new TimeOnly(Math.Clamp(settings.Hour, 0, 23), 0)))
            .ToList();
    }

    public static string BuildBody(WorkReportPeriod period, IReadOnlyList<DailyWorkTask> tasks, DateTime? generatedAt = null)
    {
        var now = generatedAt ?? Now;
        var date = DateOnly.FromDateTime(now);
        var completed = tasks.Where(x => x.Completed && x.CompletedAt is not null
            && TimeZoneInfo.ConvertTime(x.CompletedAt.Value, WorkTimeZone).DateTime <= now
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.CompletedAt.Value, WorkTimeZone).DateTime) >= period.Start
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x.CompletedAt.Value, WorkTimeZone).DateTime) <= period.End).ToList();
        var pending = tasks.Where(x => !x.Completed).ToList();
        var text = new StringBuilder(period.Title + "\n");
        text.AppendLine($"统计周期：{period.Start:yyyy-MM-dd} 至 {period.End:yyyy-MM-dd}");
        text.AppendLine($"统计截至：{now:yyyy-MM-dd HH:mm}（北京时间）");
        text.AppendLine($"本周期已完成 {completed.Count} 项，当前待完成 {pending.Count} 项。\n");
        text.AppendLine("【本周期已完成】");
        if (completed.Count == 0) text.AppendLine("本周期暂无完成记录。");
        foreach (var task in completed) text.AppendLine($"✓ {task.Title} — 已完成");
        text.AppendLine("\n【待完成及需要注意】");
        if (pending.Count == 0) text.AppendLine("暂无待完成事项。");
        foreach (var task in pending.OrderBy(x => x.DueAt ?? DateTimeOffset.MaxValue))
        {
            var due = task.DueAt is null ? (DateOnly?)null
                : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(task.DueAt.Value, WorkTimeZone).DateTime);
            var attention = due < date ? "已逾期，请优先处理" : due == date ? "今日截止，请注意" : "待完成";
            text.AppendLine($"○ {task.Title} — {attention}" + (due is null ? "" : $"（截止 {due:yyyy-MM-dd}）"));
        }
        return text.ToString();
    }
}
