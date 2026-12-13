using System.Text.RegularExpressions;
using System.Net;
using System.IO;
using System.Text;
using MimeKit;
using MailDigitalEmployee.App.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;

namespace MailDigitalEmployee.App.Services;

public sealed partial class ImapMailService
{
    public async Task TestConnectionAsync(MailConnectionSettings settings, CancellationToken cancellationToken)
    {
        WorkspaceProfile.RequireMailAccess();
        Validate(settings);
        using var client = new ImapClient();
        await client.ConnectAsync(settings.Host, settings.Port, MapSecurity(settings.Security), cancellationToken);
        await client.AuthenticateAsync(settings.Username, settings.AuthorizationCode, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }

    public async Task<IReadOnlyList<MailMessageSnapshot>> FetchRecentAsync(MailConnectionSettings settings, int maximum, CancellationToken cancellationToken)
    {
        WorkspaceProfile.RequireMailAccess();
        Validate(settings);
        using var client = new ImapClient();
        await client.ConnectAsync(settings.Host, settings.Port, MapSecurity(settings.Security), cancellationToken);
        await client.AuthenticateAsync(settings.Username, settings.AuthorizationCode, cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
        var messageIds = await client.Inbox.SearchAsync(SearchQuery.All, cancellationToken);
        var result = new List<MailMessageSnapshot>();
        foreach (var uid in messageIds.TakeLast(Math.Clamp(maximum, 1, 100)).Reverse())
        {
            var message = await client.Inbox.GetMessageAsync(uid, cancellationToken);
            var body = ExtractReadableBody(message);
            result.Add(new MailMessageSnapshot
            {
                MessageId = string.IsNullOrWhiteSpace(message.MessageId) ? $"{settings.Username}:{uid.Id}" : message.MessageId,
                Sender = ChineseTextRepair.Repair(message.From.Mailboxes.FirstOrDefault()?.Name ?? message.From.ToString()),
                Subject = ChineseTextRepair.Repair(message.Subject ?? "（无主题）"),
                Body = body.Length > 12_000 ? body[..12_000] : body,
                ReceivedAt = message.Date,
            });
        }
        await client.DisconnectAsync(true, cancellationToken);
        return result;
    }

    private static void Validate(MailConnectionSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Host)) throw new InvalidOperationException("请填写 IMAP 服务器。");
        if (settings.Port is < 1 or > 65535) throw new InvalidOperationException("IMAP 端口须为 1 至 65535。");
        if (string.IsNullOrWhiteSpace(settings.Username)) throw new InvalidOperationException("请填写完整邮箱账号。");
        if (string.IsNullOrWhiteSpace(settings.AuthorizationCode)) throw new InvalidOperationException("请填写邮箱授权码。");
    }

    public static string HtmlToText(string html)
    {
        html = Regex.Replace(html, @"<(script|style)\b[^>]*>[\s\S]*?</\1>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<br\s*/?>|</(?:p|div|tr|li)\s*>", "\n", RegexOptions.IgnoreCase);
        return WebUtility.HtmlDecode(StripHtml().Replace(html, " ")).Trim();
    }

    public static string ExtractReadableBody(MimeMessage message)
    {
        var parts = message.BodyParts.OfType<TextPart>().Where(x => !x.IsAttachment).ToList();
        var part = parts.FirstOrDefault(x => x.IsPlain) ?? parts.FirstOrDefault(x => x.IsHtml);
        if (part is null) return "";
        string Normalize(string text) => ChineseTextRepair.Repair(part.IsHtml ? HtmlToText(text) : text);
        var text = Normalize(part.Text);
        if (!text.Contains('\uFFFD') || part.Content is null) return text;
        // Recover from original MIME bytes when an incorrect declared charset already lost characters.
        using var bytes = new MemoryStream();
        part.Content.DecodeTo(bytes);
        var recovered = Normalize(Encoding.Latin1.GetString(bytes.ToArray()));
        return ChineseTextRepair.ReadabilityScore(recovered) > ChineseTextRepair.ReadabilityScore(text) ? recovered : text;
    }

    private static SecureSocketOptions MapSecurity(MailSecurityMode mode) => mode switch
    {
        MailSecurityMode.SslTls => SecureSocketOptions.SslOnConnect,
        MailSecurityMode.StartTls => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.None,
    };

    [GeneratedRegex("<[^>]+>|&nbsp;", RegexOptions.IgnoreCase)]
    private static partial Regex StripHtml();
}
