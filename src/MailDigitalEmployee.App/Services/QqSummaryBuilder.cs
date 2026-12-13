using System.Text.RegularExpressions;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public static class QqSummaryBuilder
{
    public static string Tasks(IReadOnlyList<LocalTodoTask> tasks, bool includeTitles, MailSafetySettings safety)
    {
        var active = tasks.Where(x => x.DeletedAt is null && x.ReportKey is null).ToList();
        var open = active.Where(x => !x.IsCompleted).ToList();
        var today = WorkSummaryService.Now.Date;
        var text = $"邮箱助手 · 待办概览\n当前待完成 {open.Count} 项，已完成 {active.Count(x => x.IsCompleted)} 项。\n其中逾期 {open.Count(x => x.DueDate?.Date < today)} 项，今日截止 {open.Count(x => x.DueDate?.Date == today)} 项。";
        if (!includeTitles) return text + "\n任务标题未开启共享，请在本机查看详情。";
        var safe = open.Where(x => Safe(x.Title, safety)).OrderBy(x => x.DueDate ?? DateTime.MaxValue).Take(5).ToList();
        return text + "\n" + string.Join("\n", safe.Select(x => "• " + Plain(x.Title))) + "\n仅展示最多5条通过本机检查的标题，不含邮件正文。";
    }
    public static string Report(WorkReportPeriod period, IReadOnlyList<LocalTodoTask> tasks, DateTime now, bool includeTitles, MailSafetySettings safety)
    {
        var active = tasks.Where(x => x.DeletedAt is null && x.ReportKey is null).ToList();
        var completed = active.Where(x => x.CompletedAt is { } at && TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone).DateTime <= now
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone).DateTime) >= period.Start
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone).DateTime) <= period.End).ToList();
        var pending = active.Where(x => !x.IsCompleted).ToList();
        var text = $"邮箱助手 · {period.Name}\n周期：{period.Start:yyyy-MM-dd} 至 {period.End:yyyy-MM-dd}\n截至：{now:MM-dd HH:mm}（北京时间）\n本周期完成 {completed.Count} 项，当前待完成 {pending.Count} 项，逾期 {pending.Count(x => x.DueDate?.Date < now.Date)} 项。\nHTML 和 Markdown 完整报告保存在本机。";
        if (includeTitles) text += "\n本周期完成（最多5条）：\n" + string.Join("\n", completed.Where(x => Safe(x.Title, safety)).Take(5).Select(x => "• " + Plain(x.Title)));
        return text;
    }
    private static bool Safe(string title, MailSafetySettings safety) => MailSafetyPolicy.Evaluate(new() { MessageId = "title", Sender = "", Subject = title, Body = "" }, safety) is null;
    private static string Plain(string title)
    {
        var text = Regex.Replace(title, @"https?://\S+|www\.\S+|[\r\n\t<>@]", " ", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        return text[..Math.Min(text.Length, 100)];
    }
}
