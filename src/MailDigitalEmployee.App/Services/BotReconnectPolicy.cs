using System.IO;

namespace MailDigitalEmployee.App.Services;

public sealed class BotReconnectPolicy(Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    public static TimeSpan Delay(int failures) => TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, Math.Clamp(failures - 1, 0, 4))));
    public Task WaitAsync(int failures, CancellationToken ct) => (wait ?? Task.Delay)(Delay(failures), ct);
    public static bool RetryAuthentication(NotificationApiException error) => error.Retryable || error.Code is 429 or >= 500 and <= 599;
}

public sealed class BotSocketClosedException(int? code) : IOException(code is { } value ? $"远端关闭事件连接（代码{value}）" : "远端关闭事件连接")
{
    public int? Code { get; } = code;
}
