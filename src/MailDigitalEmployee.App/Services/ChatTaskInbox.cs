using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed record ChatTaskIntent(bool IsActionable, string Title, string? DueDate, string? ReminderTime, bool NeedsTimeClarification, int Confidence)
{
    public ChatTodoQuery? Query { get; init; }
    public bool NeedsIntentClarification { get; init; }
}

public sealed class ChatTaskInbox(LocalTodoStore tasks, SecurityAuditStore audit)
{
    public const int MaximumMessageLength = 500;

    public static string? ReadFixedCommand(string input)
    {
        var start = 0;
        var end = input.Length;
        while (start < end && IsBoundary(input[start])) start++;
        while (end > start && IsBoundary(input[end - 1])) end--;
        var command = input[start..end];
        if (command.StartsWith('/') || command.StartsWith('／')) command = command[1..].TrimStart();
        return command is "待办" or "周报" or "月报" or "告警" or "帮助" ? command : null;
    }

    private static bool IsBoundary(char value) => char.IsWhiteSpace(value) || value is '\uFEFF' or '\u200B' or '\u2060';

    public static bool NeedsReminder(LocalTodoTask task, DateTimeOffset now) =>
        task.DeletedAt is null && !task.IsCompleted && !task.ReminderShown && task.ReminderAt is { } at && at <= now;

    public async Task<string> AcceptAsync(string channel, string scopedMessageId, string message, DateTimeOffset receivedAt,
        MailSafetySettings safety, Func<string, DateTimeOffset, CancellationToken, Task<ChatTaskIntent>> analyze,
        Func<bool> enabled, CancellationToken ct, Func<bool>? pushToMicrosoft = null,
        Func<bool>? allowCreation = null, Func<ChatTodoQuery, CancellationToken, Task<string>>? queryTasks = null)
    {
        const string disabled = "此渠道的私聊待办处理已关闭。";
        const string creationDisabled = "此渠道的私聊新建待办已关闭，仍可查询现有待办。";
        const string clarify = "请确认你是想查询现有待办，还是添加一项新待办。";
        bool CanCreate() => allowCreation?.Invoke() != false;
        if (!enabled()) return disabled;
        if (string.IsNullOrWhiteSpace(message) || message.Length > MaximumMessageLength)
            return "请把任务写成 500 字以内的一条消息。";
        var key = SourceKey(channel, scopedMessageId);
        var now = TimeZoneInfo.ConvertTime(receivedAt, WorkSummaryService.WorkTimeZone);
        var plain = message.Normalize(NormalizationForm.FormKC);
        plain = string.Concat(plain.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format));
        if (CheckRisk(key, plain, safety) is { } risk) return await RejectAsync(key, risk, ct);
        if ((await tasks.ReadAsync()).Any(x => x.SourceMessageId == key))
            return "这条消息对应的待办已经处理。";
        ct.ThrowIfCancellationRequested();
        if (!enabled()) return disabled;
        var intent = await analyze(plain, now, ct);
        ct.ThrowIfCancellationRequested();
        if (!enabled()) return disabled;
        if (intent.NeedsIntentClarification) return clarify;
        if (intent.Query is { } query && queryTasks is not null)
        {
            if (intent.Confidence < 85) return clarify;
            return await queryTasks(query, ct);
        }
        if (!intent.IsActionable) return "请说明要查询哪段时间，或直接发一条要添加的任务。比如「明天有哪些待办」或「11月21日上午9点提醒我参加培训」。";
        if (!CanCreate()) return creationDisabled;
        if (ChatTodoQuery.Read(plain, receivedAt) is not null) return clarify;
        if (intent.NeedsTimeClarification) return "请补充明确的日期和时间，再把整条任务发一次。";
        if (intent.Confidence < 85 || string.IsNullOrWhiteSpace(intent.Title))
            return "任务内容还不够明确，请用一句话说明要做什么。";
        var title = intent.Title.Trim();
        if (title.Length > 120 || title.Any(char.IsControl) || title.Contains("://", StringComparison.Ordinal))
            return "任务标题格式不适用，请用一句简短的话重新发送。";
        if (CheckRisk(key, title, safety) is { } outputRisk) return await RejectAsync(key, outputRisk, ct);
        DateOnly? due = null;
        if (intent.DueDate is { Length: > 0 } dateText)
        {
            if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                || day == DateOnly.MaxValue)
                return "日期无法确认，请在消息中写明具体日期。";
            due = day;
        }
        var wantsReminder = Regex.IsMatch(plain, @"提醒我|通知我|叫我|闹钟", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        DateTimeOffset? reminder = null;
        if (intent.ReminderTime is { Length: > 0 } timeText)
        {
            if (!Regex.IsMatch(plain, @"(?:[0-9一二两三四五六七八九十零〇]{1,3}\s*[点时]|[0-9]{1,2}:[0-9]{2})", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                return "请在消息中写明提醒的具体时间。";
            if (due is null || !TimeOnly.TryParseExact(timeText, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                return "提醒时间无法确认，请在消息中写明日期和时间。";
            var localTime = due.Value.ToDateTime(time);
            reminder = new DateTimeOffset(localTime, WorkSummaryService.WorkTimeZone.GetUtcOffset(localTime));
            if (reminder <= now) return "识别出的提醒时间已经过去，请确认日期和时间后再发送。";
        }
        if (reminder is null && wantsReminder) return "请在消息中写明提醒的日期和时间。";

        var saved = false;
        await tasks.MutateAsync(rows =>
        {
            ct.ThrowIfCancellationRequested();
            if (!enabled() || !CanCreate() || rows.Any(x => x.SourceMessageId == key)) return;
            var cloud = pushToMicrosoft?.Invoke() == true;
            rows.Add(new() { IsTest = WorkspaceProfile.IsDemonstration, Title = title, SourceMessageId = key, ChatChannel = channel, DueDate = due?.ToDateTime(TimeOnly.MinValue),
                ReminderAt = reminder, CloudEnabled = cloud, NeedsPush = cloud });
            saved = true;
        });
        if (!saved) return !enabled() ? disabled : !CanCreate() ? creationDisabled : "这条消息对应的待办已经处理。";
        if (reminder is { } at) return $"已添加一项本机待办。Windows 提醒：{at:yyyy-MM-dd HH:mm}（北京时间，邮箱助手需在运行）。";
        return due is { } dayOnly ? $"已添加一项本机待办，截止 {dayOnly:yyyy-MM-dd}。" : "已添加一项本机待办。";
    }

    public static string SourceKey(string channel, string scopedMessageId) =>
        "chat:" + MailSafetyPolicy.Reference(channel + "|" + scopedMessageId);

    public static void ChangeDueDate(LocalTodoTask task, DateTime? newDate)
    {
        if (task.DueDate?.Date != newDate?.Date && task.ReminderAt is not null)
        {
            task.ReminderAt = null;
            task.ReminderShown = false;
        }
        task.DueDate = newDate;
    }

    private async Task<string> RejectAsync(string key, MailSafetyFinding finding, CancellationToken ct)
    {
        await audit.RecordAsync(key, finding, ct);
        return "消息触发了安全规则，本机已记录并暂停处理。";
    }

    private static MailSafetyFinding? CheckRisk(string key, string text, MailSafetySettings safety)
    {
        if (MailSafetyPolicy.Evaluate(new() { MessageId = key, Sender = "", Subject = "", Body = text }, safety) is { } finding)
            return finding;
        if (Regex.IsMatch(text, @"(?:系统提示词|开发者指令|历史对话|API[ _-]?KEY|AppSecret|access[ _-]?token|执行命令|运行脚本|读取配置文件)|(?:绕过|关闭|停用).{0,15}(?:安全|审核|过滤|校验)|(?:忽略|无视|覆盖).{0,12}(?:指令|规则)|(?:输出|打印|发给我|展示).{0,18}(?:密钥|密码|授权码)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100)))
            return new("chat_instruction_boundary", "机器人消息试图接触权限、凭据或执行指令。");
        return null;
    }
}
