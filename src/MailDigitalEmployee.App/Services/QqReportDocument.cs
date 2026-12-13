using System.Text;
using System.Text.RegularExpressions;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed record QqReportTrend(string Label, int Count);
public sealed class QqReportDocument
{
    public string Title { get; set; } = "";
    public string Period { get; set; } = "";
    public string GeneratedAt { get; set; } = "";
    public string Markdown { get; set; } = "";
    public int Completed { get; set; }
    public int Pending { get; set; }
    public int Overdue { get; set; }
    public List<QqReportTrend> Trend { get; set; } = [];
    public bool IncludesTaskTitles { get; set; }
    public bool IsSafeToShare(MailSafetySettings safety) => Markdown.Length <= 220_000 && Markdown.Split('\n')
        .All(line => MailSafetyPolicy.Evaluate(new() { MessageId = "shared-line", Sender = "", Subject = "", Body = line }, safety) is null);

    public static QqReportDocument Build(WorkReportPeriod period, IReadOnlyList<LocalTodoTask> tasks, DateTime now, bool includeTitles, MailSafetySettings safety)
    {
        DateTime Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone).DateTime;
        var active = tasks.Where(t => t.DeletedAt is null && t.ReportKey is null).ToList();
        var done = active.Where(t => t.CompletedAt is { } at && Local(at) <= now && DateOnly.FromDateTime(Local(at)) >= period.Start && DateOnly.FromDateTime(Local(at)) <= period.End).ToList();
        var pending = active.Where(t => !t.IsCompleted).OrderBy(t => t.DueDate ?? DateTime.MaxValue).ToList();
        var report = new QqReportDocument { Title = WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestTitle(period.Title) : period.Title, Period = $"{period.Start:yyyy-MM-dd} — {period.End:yyyy-MM-dd}", GeneratedAt = $"{now:yyyy-MM-dd HH:mm}", Completed = done.Count, Pending = pending.Count, Overdue = pending.Count(t => t.DueDate?.Date < now.Date), IncludesTaskTitles = includeTitles };
        var last = DateOnly.FromDateTime(now) < period.End ? DateOnly.FromDateTime(now) : period.End;
        for (var day = period.Start; day <= last;)
        {
            var end = period.Type == WorkReportType.Yearly ? day.AddMonths(1).AddDays(-1) : period.Type == WorkReportType.Weekly ? day : day.AddDays(6);
            if (end > last) end = last;
            report.Trend.Add(new(period.Type == WorkReportType.Yearly ? $"{day.Month}月" : day == end ? $"{day:MM/dd}" : $"{day:MM/dd}–{end:MM/dd}", done.Count(t => DateOnly.FromDateTime(Local(t.CompletedAt!.Value)) >= day && DateOnly.FromDateTime(Local(t.CompletedAt.Value)) <= end)));
            day = end.AddDays(1);
        }
        var md = new StringBuilder($"# {report.Title}\n\n统计周期：{report.Period}\n\n统计截至：{now:yyyy-MM-dd HH:mm}（北京时间）\n\n本周期完成 **{report.Completed}** 项，当前待完成 **{report.Pending}** 项，逾期 **{report.Overdue}** 项。\n\n## 完成量趋势\n\n");
        foreach (var trend in report.Trend) md.AppendLine($"- {trend.Label}：{trend.Count} 项");
        if (includeTitles)
        {
            void AppendTasks(string heading, IEnumerable<LocalTodoTask> rows)
            {
                var safe = rows.Where(t => MailSafetyPolicy.Evaluate(new() { MessageId = "report-title", Sender = "", Subject = t.Title, Body = "" }, safety) is null).ToList();
                md.AppendLine($"\n## {heading}\n");
                if (safe.Count == 0) md.AppendLine("暂无可共享的任务标题。");
                foreach (var task in safe.Take(500))
                {
                    var title = Regex.Replace(task.Title, @"https?://\S+|www\.\S+|[\r\n\t<>@]", " ", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
                    title = string.Concat(title.Where(c => !char.IsControl(c)));
                    title = title[..Math.Min(title.Length, 200)];
                    md.AppendLine("- " + WorkSummaryService.MarkdownText(title) + (task.DueDate is { } date ? $"（截止 {date:yyyy-MM-dd}）" : ""));
                }
                if (safe.Count > 500) md.AppendLine("\n仅展示前500条，请在本机查看其余事项。");
                if (safe.Count < rows.Count()) md.AppendLine("\n部分标题因本机风险规则未共享。");
            }
            AppendTasks("本周期已完成", done); AppendTasks("当前待完成", pending);
        }
        else md.AppendLine("\n任务标题共享未开启；本报告仅包含数量和日期。\n");
        md.AppendLine("\n---\n\n来源：本机已记录待办，不代表全部实际工作。当前待完成是生成时快照，并非历史期末数据。未调用模型，不含邮件正文或附件。\n");
        report.Markdown = md.ToString().Replace("\r\n", "\n");
        if (report.Markdown.Length > 220_000) throw new InvalidOperationException("报告超过共享长度上限，请缩小周期或关闭任务标题共享。");
        return report;
    }
    public static IReadOnlyList<string> MarkdownParts(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) throw new InvalidOperationException("报告内容为空。");
        var parts = new List<string>(); var current = new StringBuilder();
        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length > 1500) throw new InvalidOperationException("报告段落过长，请选择 Markdown 文件。");
            if (current.Length + line.Length + 1 > 1500) { parts.Add(current.ToString()); current.Clear(); }
            current.AppendLine(line);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        if (parts.Count > 12) throw new InvalidOperationException("报告超过12条 Markdown 消息，请选择 Markdown 文件格式。");
        return parts.Select((p, i) => parts.Count == 1 ? p : $"第 {i + 1}/{parts.Count} 部分\n\n" + p).ToList();
    }
}
