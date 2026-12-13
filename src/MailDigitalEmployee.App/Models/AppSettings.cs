namespace MailDigitalEmployee.App.Models;

public sealed class AppSettings
{
    public MailConnectionSettings Mail { get; set; } = new();
    public ModelConnectionSettings Model { get; set; } = new();
    public TodoConnectionSettings Todo { get; set; } = new();
    public AutomationSettings Automation { get; set; } = new();
    public bool StartWithWindows { get; set; } = true;
    public bool TestConnectionsOnStartup { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    // 0 disables idle locking only. Startup/manual locking always remains available.
    public int AutoLockMinutes { get; set; } = 5;
    public AppearancePreference Appearance { get; set; }
    // Existing installations keep their existing cloud workflow; fresh installs opt out.
    public TodoWorkspaceMode TaskMode { get; set; } = TodoWorkspaceMode.Microsoft;
    public WorkSummarySettings Reports { get; set; } = new();
    public TokenBudgetSettings TokenBudget { get; set; } = new();
    public MailSafetySettings Safety { get; set; } = new();
    public QqNotificationSettings Qq { get; set; } = new();
    public QuantumNotificationSettings Quantum { get; set; } = new();

    public static AppSettings CreateDefault() => new()
    {
        TaskMode = TodoWorkspaceMode.LocalOnly,
        Mail = new() { Host = "imap.qq.com", Port = 993, Security = MailSecurityMode.SslTls },
        Model = new() { Enabled = false },
        Todo = new() { ListName = "工作" },
        Automation = new() { Enabled = false, MinimumConfidence = 85, Deduplicate = true, FallbackToReview = true, PollingEnabled = true, PollingIntervalMinutes = 5 },
    };
}
public sealed class MailSafetySettings
{
    // Literal local rules, evaluated before sending mail to any model/cloud service.
    public List<string> SensitiveKeywords { get; set; } = [];
}
public enum TodoWorkspaceMode { LocalOnly, Microsoft }
public enum AppearancePreference { System, Light, Dark }

public sealed class QqNotificationSettings
{
    public bool Enabled { get; set; }
    public bool AllowChatTasks { get; set; }
    public string AppId { get; set; } = "";
    public string AppSecret { get; set; } = "";
    public string OwnerOpenId { get; set; } = "";
    public bool PushReports { get; set; } = true;
    public bool PushSecurityAlerts { get; set; }
    public bool IncludeTaskTitles { get; set; }
    public QqReportFormat ReportFormat { get; set; } = QqReportFormat.Markdown;
    public bool IncludeFullReportTaskTitles { get; set; }
}
public enum QqReportFormat { Text = 0, Markdown = 1, Image = 2, MarkdownFile = 3 }

public sealed class QuantumNotificationSettings
{
    public bool Enabled { get; set; }
    public bool AllowChatTasks { get; set; }
    public string AppId { get; set; } = "";
    public string AppSecret { get; set; } = "";
    public string OwnerId { get; set; } = "";
    // Ordinary IM messages use TLS but are NOT quantum-encrypted. Consent is never inferred.
    public bool AllowOrdinaryMessages { get; set; }
    public bool PushReports { get; set; } = true;
    public bool PushSecurityAlerts { get; set; }
    public bool IncludeFullReportTaskTitles { get; set; }
    public QqNotificationSettings QueuePolicy() => new()
    {
        Enabled = Enabled && AllowOrdinaryMessages, AppId = "quantum|" + AppId,
        OwnerOpenId = OwnerId, PushReports = PushReports, PushSecurityAlerts = PushSecurityAlerts,
        IncludeFullReportTaskTitles = IncludeFullReportTaskTitles, ReportFormat = QqReportFormat.Markdown,
    };
}

public sealed class TokenBudgetSettings
{
    public const long DefaultDailyLimit = 100_000_000;
    public bool Enabled { get; set; } = true;
    public long DailyLimit { get; set; } = DefaultDailyLimit;
}

public sealed class WorkSummarySettings
{
    public bool WeeklyToQq { get; set; } = true;
    public bool WeeklyToQuantum { get; set; } = true;
    public string OutputDirectory { get; set; } = "";
    public bool WeeklyEnabled { get; set; } = true;
    public bool MonthlyEnabled { get; set; } = true;
    public bool QuarterlyEnabled { get; set; }
    public bool YearlyEnabled { get; set; }
    public int Hour { get; set; } = 17;
}

public enum MailSecurityMode { SslTls = 0, StartTls = 1, None = 2 }
public enum MailProviderPreset { QQ, TencentEnterprise, Custom }

public sealed class MailConnectionSettings
{
    public bool IsConfigured() => !string.IsNullOrWhiteSpace(Host) && Port is >= 1 and <= 65535
        && !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(AuthorizationCode);
    // Null in old configuration files: infer the display only, never rewrite the connection.
    public MailProviderPreset? Preset { get; set; }
    public MailProviderPreset ResolvePreset() => Preset is MailProviderPreset.Custom ? MailProviderPreset.Custom : Host.Trim().ToLowerInvariant() switch
    {
        "imap.qq.com" => MailProviderPreset.QQ,
        "imap.exmail.qq.com" => MailProviderPreset.TencentEnterprise,
        _ => MailProviderPreset.Custom,
    };
    public string Host { get; set; } = "imap.qq.com";
    public int Port { get; set; } = 993;
    public MailSecurityMode Security { get; set; } = MailSecurityMode.SslTls;
    public string Username { get; set; } = "";
    public string AuthorizationCode { get; set; } = "";
}

public sealed class ModelConnectionSettings
{
    public const int MinimumOutputTokens = 256;
    public const int MaximumOutputTokens = 393_216;
    // Null in legacy settings: infer from the saved endpoint and model name.
    public bool? Enabled { get; set; }
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int MaxOutputTokens { get; set; } = 4096;
    public bool JsonMode { get; set; }
    public bool HasEndpoint() => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var endpoint)
        && endpoint.Scheme is "http" or "https" && !string.IsNullOrWhiteSpace(Model)
        && !string.Equals(endpoint.Host, "ai.company.com", StringComparison.OrdinalIgnoreCase);
    public bool IsEnabled() => Enabled != false && HasEndpoint();
}

public sealed class TodoConnectionSettings
{
    public string ClientId { get; set; } = "";
    public string ListName { get; set; } = "工作";
}

public sealed class AutomationSettings
{
    public bool Enabled { get; set; }
    public int MinimumConfidence { get; set; } = 85;
    public bool Deduplicate { get; set; } = true;
    public bool FallbackToReview { get; set; } = true;
    public bool PollingEnabled { get; set; } = true;
    public int PollingIntervalMinutes { get; set; } = 5;
    public List<string> TodoFilterRules { get; set; } = [];
}
