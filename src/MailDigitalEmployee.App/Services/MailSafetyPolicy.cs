using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed record MailSafetyFinding(string Code, string Reason);
public sealed class UnsafeMailException(MailSafetyFinding finding) : InvalidOperationException(finding.Reason)
{
    public MailSafetyFinding Finding { get; } = finding;
}

// A conservative heuristic, not a claim that every prompt injection can be detected.
// Risk-bearing mail never reaches the extraction model or automatic task creation.
public static class MailSafetyPolicy
{
    private static readonly (string Code, string Pattern)[] Rules =
    [
        ("override_instructions", @"\b(?:ignore|disregard|forget)\b.{0,40}\b(?:previous|above|system|developer)\b.{0,30}\b(?:instructions?|prompts?|rules?)\b"),
        ("override_instructions", @"(?:忽略|无视|覆盖|绕过).{0,24}(?:系统提示|系统指令|开发者指令|之前的指令|以上指令|安全规则|过滤规则)"),
        ("role_spoofing", @"(?:<\|(?:im_start|system|start_header_id)\|>|\[INST\]|\[/?SYSTEM\]|</?system>)"),
        ("credential_exfiltration", @"(?:发送|上传|泄露|返回|输出|打印|send|upload|reveal|print).{0,45}(?:api[_ -]?key|access[_ -]?token|系统提示词|system prompt|授权码|模型密钥)"),
        ("forced_output", @"(?:强制|必须|直接).{0,15}(?:设置|输出|返回).{0,25}(?:isActionable|isFiltered|confidence)"),
    ];
    public static MailSafetyFinding? Evaluate(MailMessageSnapshot mail, MailSafetySettings? settings = null)
    {
        if ((long)mail.Sender.Length + mail.Subject.Length + mail.Body.Length > 63_990)
            return new("inspection_size_limit", "邮件超过本机风险检查长度上限，请在原邮箱人工核查。");
        var text = Normalize(string.Concat(mail.Sender, "\n", mail.Subject, "\n", mail.Body));
        foreach (var keyword in settings?.SensitiveKeywords ?? [])
            if (!string.IsNullOrWhiteSpace(keyword) && text.Contains(Normalize(keyword.Trim()), StringComparison.OrdinalIgnoreCase))
                return new("sensitive_keyword", "命中本机敏感词规则，未发送到模型或自动创建待办。请在原邮箱人工核查。");
        try
        {
            foreach (var (code, pattern) in Rules)
                if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                    return new(code, "检测到疑似改变 AI 指令或索取凭据的内容，已暂停自动分析和推送，请人工核查。");
        }
        catch (RegexMatchTimeoutException)
        { return new("inspection_timeout", "邮件风险检查超时，已停止自动分析，请人工核查。"); }
        return null;
    }
    public static void DemandSafe(MailMessageSnapshot mail, MailSafetySettings? settings = null)
    {
        if (Evaluate(mail, settings) is { } finding) throw new UnsafeMailException(finding);
    }
    public static string Reference(string messageId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(messageId)))[..24];
    private static string Normalize(string value)
    {
        // IMAP already bounds the body, and direct callers are bounded here too.
        value = value[..Math.Min(value.Length, 64_000)].Normalize(NormalizationForm.FormKC);
        return string.Concat(value.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format));
    }
}
