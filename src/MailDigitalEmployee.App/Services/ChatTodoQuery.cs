using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed partial record ChatTodoQuery(DateOnly? Start, DateOnly? End)
{
    public const string Help = "也可以问「明天有啥事要做」或「本周还有哪些事没干」。";
    private const int MaximumResults = 8;

    public static ChatTodoQuery? Read(string message, DateTimeOffset receivedAt)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > ChatTaskInbox.MaximumMessageLength) return null;
        var text = string.Concat(message.Normalize(NormalizationForm.FormKC).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)).Trim();
        if (Creation().IsMatch(text) || MailSafetyPolicy.Evaluate(new() { MessageId = "chat-query", Subject = "", Sender = "", Body = text }) is not null) return null;
        var dates = TimeExpression().Matches(text);
        // A short command such as “明天待办” has no question word.
        var otherText = TimeExpression().Replace(text, "");
        var isShortCommand = dates.Count > 0 && ShortQuery().IsMatch(otherText);
        if (!isShortCommand && !Question().IsMatch(text)) return null;
        if (dates.Count != 1) return new(null, null);

        var clock = TimeZoneInfo.ConvertTime(receivedAt, WorkSummaryService.WorkTimeZone);
        var today = DateOnly.FromDateTime(clock.DateTime);
        var match = dates[0];
        if (match.Groups["month"].Success)
        {
            var year = match.Groups["year"].Success ? match.Groups["year"].Value : today.Year.ToString(CultureInfo.InvariantCulture);
            var iso = $"{year}-{match.Groups["month"].Value.PadLeft(2, '0')}-{match.Groups["day"].Value.PadLeft(2, '0')}";
            return DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? new(date, date) : new(null, null);
        }

        var token = match.Value;
        var offset = token switch { "昨天" => -1, "今天" or "今日" or "当天" => 0, "明天" or "明日" or "明儿" => 1, "后天" => 2, _ => (int?)null };
        if (offset is { } dayOffset) { var day = today.AddDays(dayOffset); return new(day, day); }
        var shift = token.StartsWith('下') ? 1 : token.StartsWith('上') ? -1 : 0;
        if (token.EndsWith('月'))
        {
            var period = WorkSummaryService.GetPeriod(WorkReportType.Monthly, today.AddMonths(shift));
            return new(period.Start, period.End);
        }
        var week = WorkSummaryService.GetPeriod(WorkReportType.Weekly, today.AddDays(shift * 7));
        var dayOfWeek = "一二三四五六日天".IndexOf(token[^1]);
        if (dayOfWeek >= 0) { var day = week.Start.AddDays(Math.Min(dayOfWeek, 6)); return new(day, day); }
        return token.EndsWith('末') ? new(week.Start.AddDays(5), week.End) : new(week.Start, week.End);
    }

    public string Format(IReadOnlyList<LocalTodoTask> tasks, MailSafetySettings safety)
    {
        if (Start is not { } start || End is not { } end)
            return "请指定一个日期或周期，例如「明天有啥事要做」「本周还有哪些待办」或「11月21日有哪些待办」。";

        var rows = tasks.Where(task => !task.IsCompleted && task.DeletedAt is null && task.ReportKey is null)
            .Select(task => new { Task = task, Day = PlannedDate(task) })
            .Where(row => row.Day >= start && row.Day <= end)
            .OrderBy(row => row.Day).ThenBy(row => row.Task.ReminderAt is null).ThenBy(row => row.Task.ReminderAt)
            .ThenBy(row => row.Task.Title, StringComparer.CurrentCulture)
            .ToList();
        var period = start == end ? $"{start:yyyy-MM-dd}" : $"{start:yyyy-MM-dd} 至 {end:yyyy-MM-dd}";
        var reply = new StringBuilder($"{period}（北京时间）\n未完成待办 {rows.Count} 项");
        if (rows.Count == 0) return reply.ToString();
        var shown = 0;
        var withheld = 0;
        foreach (var row in rows)
        {
            var task = row.Task;
            var title = ShareableTitle(task.Title, safety);
            if (title is null) { withheld++; continue; }
            if (shown == MaximumResults) continue;
            var day = row.Day!.Value;
            var time = task.ReminderAt is { } at ? TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone) : (DateTimeOffset?)null;
            var dateLabel = time is { } reminder && DateOnly.FromDateTime(reminder.DateTime) == day
                ? $"{day:MM-dd} {reminder:HH:mm}" : $"{day:MM-dd}";
            reply.Append('\n').Append(dateLabel).Append(" · ").Append(title);
            shown++;
        }
        if (withheld > 0) reply.Append($"\n{withheld} 项标题按本机安全规则隐藏。");
        if (rows.Count - withheld > shown) reply.Append($"\n还有 {rows.Count - withheld - shown} 项，请在邮箱助手查看。");
        return reply.ToString();
    }

    private static DateOnly? PlannedDate(LocalTodoTask task)
    {
        if (task.DueDate is { } due) return DateOnly.FromDateTime(due);
        return task.ReminderAt is { } at ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone).DateTime) : null;
    }

    private static string? ShareableTitle(string title, MailSafetySettings safety)
    {
        if (MailSafetyPolicy.Evaluate(new() { MessageId = "chat-query", Sender = "", Subject = title, Body = "" }, safety) is not null) return null;
        var plain = SharedContent().Replace(title.Normalize(NormalizationForm.FormKC), " ");
        plain = string.Concat(plain.Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)).Trim();
        if (plain.Length == 0) return "（标题已隐藏）";
        var limit = Math.Min(plain.Length, 48);
        if (char.IsHighSurrogate(plain[limit - 1])) limit--;
        return limit == plain.Length ? plain : plain[..limit] + "…";
    }

    [GeneratedRegex(@"(?:帮我|给我|请|我要|我想)?\s*(?:新增|新建|添加|创建|记录|记一下|记下来|设置提醒|提醒我|通知我|删除|取消|修改|标记完成)")]
    private static partial Regex Creation();

    [GeneratedRegex(@"(?:有(?:没有|哪些|什么|啥|几项|几个|多少)|哪些|什么|啥|几项|几个|多少).{0,22}(?:待办|任务|事|安排|没做|没干|没处理|未完成|没完成|要做|要干)|(?:做什么|做啥|干什么|干啥|忙啥|忙什么)|(?:待办|任务|事项|安排).{0,14}(?:有哪些|有什么|有啥|有多少|还有哪些)|(?:查(?:一下|看|询)?|看(?:一下|看)?|列出|列一下|告诉我).{0,28}(?:待办|任务|未完成|没做|没干|事情|安排)")]
    private static partial Regex Question();

    [GeneratedRegex(@"^[/\s]*(?:的\s*)?(?:待办(?:事项)?|未完成(?:待办|任务)?|待完成(?:待办|任务)?|任务|安排)[？?。！!\s]*$")]
    private static partial Regex ShortQuery();

    [GeneratedRegex(@"(?<!\d)(?:(?<year>\d{4})[-/](?<month>\d{1,2})[-/](?<day>\d{1,2})(?!\d)|(?:(?<year>\d{4})\s*年\s*)?(?<month>\d{1,2})\s*月\s*(?<day>\d{1,2})\s*(?:日|号))|昨天|今天|今日|当天|明天|明日|明儿|后天|(?:本|这个|这|下个|下|上个|上)\s*(?:周|星期|礼拜)(?:[一二三四五六日天末])?|(?:周|星期|礼拜)[一二三四五六日天末]|(?:本|这个|这|下个|下|上个|上)\s*月")]
    private static partial Regex TimeExpression();

    [GeneratedRegex(@"(?:https?://|www\.|mailto:)\S+|[\w.+-]+@[\w.-]+\.[a-z]{2,}|@[^\s]+|[<>\[\]\r\n\t]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SharedContent();
}
