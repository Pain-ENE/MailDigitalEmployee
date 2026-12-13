using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class SecureSettingsStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MailDigitalEmployee.Settings.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;

    public SecureSettingsStore(string? dataDirectory = null)
        => _path = Path.Combine(dataDirectory ?? WorkspaceProfile.Directory, "settings.json");

    public async Task<AppSettings> LoadAsync()
    {
        if (!File.Exists(_path)) return AppSettings.CreateDefault();
        var content = await File.ReadAllTextAsync(_path);
        var settings = JsonSerializer.Deserialize<AppSettings>(content, JsonOptions) ?? AppSettings.CreateDefault();
        settings.Automation ??= new AutomationSettings();
        settings.Automation.TodoFilterRules ??= [];
        settings.Reports ??= new WorkSummarySettings();
        settings.TokenBudget ??= new TokenBudgetSettings();
        settings.Safety ??= new MailSafetySettings();
        settings.Safety.SensitiveKeywords ??= [];
        settings.Qq ??= new QqNotificationSettings();
        settings.Quantum ??= new QuantumNotificationSettings();
        using var document = JsonDocument.Parse(content);
        if (!document.RootElement.TryGetProperty("Reports", out _)
            && document.RootElement.TryGetProperty("DailySummary", out var legacy)
            && legacy.TryGetProperty("Hour", out var hour) && hour.TryGetInt32(out var oldHour))
            settings.Reports.Hour = Math.Clamp(oldHour, 0, 23);
        settings.Mail.AuthorizationCode = Unprotect(settings.Mail.AuthorizationCode);
        settings.Model.ApiKey = Unprotect(settings.Model.ApiKey);
        settings.Qq.AppSecret = Unprotect(settings.Qq.AppSecret);
        settings.Qq.OwnerOpenId = Unprotect(settings.Qq.OwnerOpenId);
        settings.Quantum.AppSecret = Unprotect(settings.Quantum.AppSecret);
        settings.Quantum.OwnerId = Unprotect(settings.Quantum.OwnerId);
        return settings;
    }

    public async Task SaveAsync(AppSettings settings)
    {
        await _gate.WaitAsync();
        try
        {
        await SaveCoreAsync(settings);
        }
        finally { _gate.Release(); }
    }

    // Commit a binding without making it visible to a live notification service before persistence.
    // Merge only into the still-current saved credentials, never overwrite a newer account/profile.
    public async Task BindOwnerAsync(string channel, string appId, string secret, string owner)
    {
        await _gate.WaitAsync();
        try
        {
            var current = await LoadAsync();
            if (channel == "qq")
            {
                if (current.Qq.AppId != appId || current.Qq.AppSecret != secret || !current.Qq.Enabled || current.Qq.OwnerOpenId.Length > 0)
                    throw new InvalidOperationException("QQ 配置已改变，请重新连接后绑定。");
                current.Qq.OwnerOpenId = owner;
            }
            else if (channel == "quantum")
            {
                if (current.Quantum.AppId != appId || current.Quantum.AppSecret != secret || !current.Quantum.Enabled || !current.Quantum.AllowOrdinaryMessages || current.Quantum.OwnerId.Length > 0)
                    throw new InvalidOperationException("量子密信配置已改变，请重新连接后绑定。");
                current.Quantum.OwnerId = owner;
            }
            else throw new ArgumentException("通知渠道无效。", nameof(channel));
            await SaveCoreAsync(current);
        }
        finally { _gate.Release(); }
    }

    private async Task SaveCoreAsync(AppSettings settings)
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, JsonOptions), JsonOptions)!;
        copy.Mail.AuthorizationCode = Protect(copy.Mail.AuthorizationCode);
        copy.Model.ApiKey = Protect(copy.Model.ApiKey);
        copy.Qq.AppSecret = Protect(copy.Qq.AppSecret);
        copy.Qq.OwnerOpenId = Protect(copy.Qq.OwnerOpenId);
        copy.Quantum.AppSecret = Protect(copy.Quantum.AppSecret);
        copy.Quantum.OwnerId = Protect(copy.Quantum.OwnerId);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = _path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(copy, JsonOptions));
        File.Move(temporaryPath, _path, overwrite: true);
    }

    private static string Protect(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(bytes);
    }

    private static string Unprotect(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.StartsWith("dpapi:", StringComparison.Ordinal)) return value;
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(value[6..]), Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }
}
