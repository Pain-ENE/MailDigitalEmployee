using System.Text.Json.Serialization;

namespace MailDigitalEmployee.App.Models;

public sealed class LocalTodoTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public bool IsTest { get; set; }
    public string Notes { get; set; } = "";
    public DateTime? DueDate { get; set; }
    public string Priority { get; set; } = "中";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? AddedToOutlookCalendarAt { get; set; }
    public string? SourceMessageId { get; set; }
    public string? ChatChannel { get; set; }
    public DateTimeOffset? ReminderAt { get; set; }
    public bool ReminderShown { get; set; }
    public string? ReportKey { get; set; }
    public string? ReportFingerprint { get; set; }
    public string? ReportFilePath { get; set; }
    public string? ReportFileHash { get; set; }
    public string? ReportHtmlPath { get; set; }
    public string? ReportHtmlHash { get; set; }
    public string? ReportHtmlContent { get; set; }
    public string ReportFileError { get; set; } = "";
    public bool CloudEnabled { get; set; }
    public string? RemoteId { get; set; }
    public string? RemoteScope { get; set; }
    public string? RemoteListId { get; set; }
    public string? RemoteFingerprint { get; set; }
    public bool NeedsPush { get; set; }
    public bool CreateUncertain { get; set; }
    public bool RemoteMissing { get; set; }
    public RemoteTodoTask? ConflictCopy { get; set; }
    public string SyncError { get; set; } = "";
    [JsonIgnore] public bool IsCompleted => CompletedAt is not null;
    [JsonIgnore] public string CompletionGlyph => ReportKey is not null ? "\uE8A5" : IsCompleted ? "\uE73E" : "\uEA3A";
    [JsonIgnore] public bool CanToggleCompletion => ReportKey is null;
    [JsonIgnore] public string StateLabel => ReportKey is not null ? "工作总结" : IsCompleted ? "已完成" : "待完成";
    [JsonIgnore] public string DueLabel => ReportKey is not null ? "更新于 "+UpdatedAt.ToLocalTime().ToString("M月d日 HH:mm") : DueDate is null ? "未设置日期" : DueDate.Value.ToString("M月d日");
    [JsonIgnore] public bool CloudPaused {get;set;}
    [JsonIgnore] public string SyncLabel => ReportKey is not null ? !string.IsNullOrEmpty(ReportFileError)?"文件需检查":ReportHtmlPath is not null?"HTML + MD":ReportFilePath is not null?"Markdown":"仅本机" : CloudPaused&&CloudEnabled?"微软同步已暂停":ConflictCopy is not null ? "同步冲突" : !string.IsNullOrEmpty(SyncError) ? "同步需检查" : !CloudEnabled ? "仅本机" : NeedsPush ? "待同步" : "已同步";
    [JsonIgnore] public string SourceLabel => ReportKey is not null ? "工作总结" : ChatChannel is "qq" ? "来自 QQ" : ChatChannel is "quantum" ? "来自量子密信" : ChatChannel is "wechat" ? "来自微信" : SourceMessageId is not null ? "来自邮件" : RemoteId is not null ? "Microsoft To Do" : "手动创建";
    public void PrepareCloudRecreate()
    {
        if(!RemoteMissing)return;
        RemoteId=null;RemoteScope=null;RemoteListId=null;RemoteFingerprint=null;RemoteMissing=false;CreateUncertain=false;ConflictCopy=null;SyncError="";
    }
    private ActionItemStatus DashboardStatus => IsCompleted ? ActionItemStatus.Completed :
        CloudEnabled && RemoteId is not null ? ActionItemStatus.Synced : ActionItemStatus.LocalPending;

    internal bool MatchesDashboardRow(ActionItem row) =>
        row.MessageId.StartsWith("task:", StringComparison.Ordinal) && row.MessageId.AsSpan(5).SequenceEqual(Id) &&
        row.IsTest == IsTest && row.Sender == SourceLabel && row.Subject == Title && row.SuggestedTitle == Title &&
        row.Summary == Notes && row.DueDate == DueDate && row.Priority == Priority &&
        row.Status == DashboardStatus && row.ReceivedAt == CreatedAt;

    public ActionItem ToActionItem() => new() { IsTest=IsTest, MessageId = "task:" + Id, Sender = SourceLabel, Subject = Title, SuggestedTitle = Title, Summary = Notes,
        DueDate = DueDate, Priority = Priority, Status = DashboardStatus, ReceivedAt = CreatedAt };
}

public sealed record RemoteTodoTask(string Id, string Title, string Notes, DateTime? DueDate, string Priority,
    DateTimeOffset? CompletedAt, string Fingerprint, string? ETag = null, string? ClientMarker = null);
public sealed record RemoteTodoSnapshot(string Scope, string ListId, IReadOnlyList<RemoteTodoTask> Tasks);
