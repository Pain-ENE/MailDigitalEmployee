using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

public static class DiagnosticsExporter
{
    public static string Serialize(IEnumerable<TokenUsageEntry> entries) => JsonSerializer.Serialize(new
    {
        Version = typeof(DiagnosticsExporter).Assembly.GetName().Version?.ToString(),
        ExportedAt = DateTimeOffset.UtcNow,
        Scope = "本机调用诊断；不含邮箱地址、正文、主题、API Key、授权码、登录令牌或响应原文",
        Requests = entries.Select(x => new { x.Id, x.StartedAt, x.Purpose, x.Model, x.InputTokens, x.OutputTokens, x.TotalTokens,
            x.Estimated, x.Status, x.MailReference, x.OutputLimit, x.FinishReason, x.FailureCode, x.ResponseCharacters, x.ReasoningTokens })
    }, new JsonSerializerOptions { WriteIndented = true });
}
