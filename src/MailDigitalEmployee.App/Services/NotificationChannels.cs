namespace MailDigitalEmployee.App.Services;

public sealed record NotificationMessage(string EventId, string Kind, string Summary, QqReportDocument? Report = null, bool IsWeeklyReport = false);
public sealed record NotificationCapability(string Id, string Name, bool Implemented, bool SupportsProactivePush, string Detail);
public sealed record NotificationDelivery(bool Sent, bool RetryAutomatically, string Status);
public class NotificationApiException(int code, bool retryable, string description) : Exception(description)
{
    public int Code { get; } = code;
    public bool Retryable { get; } = retryable;
}

// Future implementations must enforce an owner allowlist, redaction, idempotency,
// bounded retries, and cancellation. Email content must never select a recipient/URL.
public interface INotificationChannel
{
    NotificationCapability Capability { get; }
    Task<NotificationDelivery> SendAsync(NotificationMessage message, CancellationToken ct);
}

public sealed class ReservedNotificationChannel(NotificationCapability capability) : INotificationChannel
{
    public NotificationCapability Capability => capability;
    public Task<NotificationDelivery> SendAsync(NotificationMessage message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Deliberately no HTTP calls, no credentials, and no fake successful connection.
        return Task.FromResult(new NotificationDelivery(false, false, "待接入：" + Capability.Detail));
    }
}

public static class NotificationChannels
{
    public static IReadOnlyList<INotificationChannel> Reserved { get; } =
    [
        new ReservedNotificationChannel(new("wechat", "个人微信机器人", false, false,
            "预留适配接口，待确认可用官方接入方式、主动通知权限和账号绑定规则。")),
    ];
}
