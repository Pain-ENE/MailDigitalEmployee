using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace MailDigitalEmployee.App.Models;

public enum ActionItemStatus { NeedsReview, Synced, Ignored, NoAction, Filtered, Completed, LocalPending, Unanalyzed }

public sealed class MailMessageSnapshot
{
    public required string MessageId { get; init; }
    public required string Sender { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public DateTimeOffset ReceivedAt { get; init; }
}

public sealed class IntentResult
{
    public bool IsFiltered { get; set; }
    public string MatchedFilterRule { get; set; } = "";
    public bool IsActionable { get; set; }
    public string Summary { get; set; } = "";
    public string TaskTitle { get; set; } = "";
    public DateTime? DueDate { get; set; }
    public string Priority { get; set; } = "中";
    public double Confidence { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class ActionItem : INotifyPropertyChanged
{
    private ActionItemStatus _status = ActionItemStatus.NeedsReview;

    public string MessageId { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset ReceivedAt { get; set; }
    public string Summary { get; set; } = "";
    public string SuggestedTitle { get; set; } = "";
    public DateTime? DueDate { get; set; }
    public string Priority { get; set; } = "中";
    public double Confidence { get; set; }
    public string Reason { get; set; } = "";
    public string MatchedFilterRule { get; set; } = "";
    public ActionItemStatus Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBadgeBackground));
            OnPropertyChanged(nameof(StatusBadgeForeground));
        }
    }
    public string? TodoTaskId { get; set; }
    public string? TodoListId { get; set; }
    public DateTimeOffset? TodoLastModifiedAt { get; set; }
    public bool IsDemo { get; set; }
    public bool IsTest { get; set; }
    public string? SecurityHoldCode { get; set; }
    public string StatusText => IsDemo ? "使用提示" : SecurityHoldCode is not null ? "风险待核查" : Status switch
    {
        ActionItemStatus.Synced => "已同步",
        ActionItemStatus.Ignored => "已忽略",
        ActionItemStatus.NoAction => "无需处理",
        ActionItemStatus.Filtered => "已过滤",
        ActionItemStatus.Completed => "已完成",
        ActionItemStatus.LocalPending => "本机待办",
        ActionItemStatus.Unanalyzed => "待手动处理",
        _ => "待审核",
    };
    [JsonIgnore]
    public Brush StatusBadgeBackground => Status switch
    {
        ActionItemStatus.Synced => new SolidColorBrush(Color.FromRgb(0xD9, 0xEA, 0xF7)),
        ActionItemStatus.Completed => new SolidColorBrush(Color.FromRgb(0xD9, 0xF3, 0xE5)),
        ActionItemStatus.Filtered => new SolidColorBrush(Color.FromRgb(0xFF, 0xF2, 0xCC)),
        ActionItemStatus.Ignored or ActionItemStatus.NoAction => new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF3)),
        _ => new SolidColorBrush(Color.FromRgb(0xE6, 0xF2, 0xF3)),
    };
    [JsonIgnore]
    public Brush StatusBadgeForeground => Status switch
    {
        ActionItemStatus.Synced => new SolidColorBrush(Color.FromRgb(0x16, 0x56, 0x88)),
        ActionItemStatus.Completed => new SolidColorBrush(Color.FromRgb(0x08, 0x7A, 0x45)),
        ActionItemStatus.Filtered => new SolidColorBrush(Color.FromRgb(0x8A, 0x5A, 0x00)),
        ActionItemStatus.Ignored or ActionItemStatus.NoAction => new SolidColorBrush(Color.FromRgb(0x59, 0x68, 0x78)),
        _ => new SolidColorBrush(Color.FromRgb(0x08, 0x7F, 0x8E)),
    };

    public static ActionItem From(MailMessageSnapshot mail, IntentResult result) => new()
    {
        MessageId = mail.MessageId, Sender = mail.Sender, Subject = mail.Subject, Body = mail.Body,
        ReceivedAt = mail.ReceivedAt, Summary = result.Summary, SuggestedTitle = result.TaskTitle,
        DueDate = result.DueDate, Priority = result.Priority, Confidence = result.Confidence, Reason = result.Reason,
        MatchedFilterRule = result.MatchedFilterRule,
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
