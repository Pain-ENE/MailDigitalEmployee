using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

public sealed record WeChatAccount(string BotId, string OwnerId, string Token, string BaseUrl);
public sealed record WeChatQr(string Ticket, string Content);
public sealed record WeChatBinding(string Status, WeChatAccount? Account, string RedirectHost);
public sealed record WeChatMessage(string Id, string Text, string Context, DateTimeOffset Time);
public sealed record WeChatUpdates(string Cursor, IReadOnlyList<WeChatMessage> Messages);
public sealed class WeChatSessionExpiredException() : InvalidOperationException("微信授权已失效，请重新扫码绑定。");

public sealed class WeChatGateway(HttpClient? client = null)
{
    private const string OfficialHost = "https://ilinkai.weixin.qq.com";
    private const string Version = "2.4.10";
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _client = client ?? DefaultClient;
    private static readonly object BaseInfo = new { channel_version = Version, bot_agent = "MailAssistant/1.17.0" };

    public async Task<WeChatQr> StartBindingAsync(string currentToken, CancellationToken ct)
    {
        var result = await CallAsync(OfficialHost, "get_bot_qrcode?bot_type=3", "", new { local_token_list =
            currentToken.Length == 0 ? Array.Empty<string>() : new[] { currentToken } }, false, ct);
        Check(result);
        var ticket = String(result, "qrcode"); var content = String(result, "qrcode_img_content");
        if (ticket.Length is < 1 or > 3000 || content.Length is < 1 or > 2500)
            throw new InvalidOperationException("微信未返回有效的绑定二维码。");
        return new(ticket, content);
    }

    public async Task<WeChatBinding> PollBindingAsync(string origin, string ticket, string pin, CancellationToken ct)
    {
        var path = "get_qrcode_status?qrcode=" + Uri.EscapeDataString(ticket);
        if (pin.Length > 0) path += "&verify_code=" + Uri.EscapeDataString(pin);
        var result = await CallAsync(origin, path, "", null, true, ct);
        Check(result);
        var status = String(result, "status");
        if (status.Length == 0) throw new InvalidOperationException("微信未返回扫码确认状态。");
        if (status != "confirmed") return new(status, null, String(result, "redirect_host"));
        var account = new WeChatAccount(String(result, "ilink_bot_id"), String(result, "ilink_user_id"), String(result, "bot_token"), String(result, "baseurl"));
        if (account.BotId.Length is < 1 or > 256 || account.OwnerId.Length is < 1 or > 256 || account.Token.Length is < 1 or > 2048)
            throw new InvalidOperationException("微信未返回可核验的本人绑定信息。");
        return new(status, account with { BaseUrl = TrustedOrigin(account.BaseUrl.Length > 0 ? account.BaseUrl : OfficialHost) }, "");
    }

    public Task NotifyAsync(WeChatAccount account, CancellationToken ct) =>
        NotifyCoreAsync(account, ct);

    private async Task NotifyCoreAsync(WeChatAccount account, CancellationToken ct) =>
        Check(await CallAsync(account.BaseUrl, "msg/notifystart", account.Token, new { base_info = BaseInfo }, false, ct));

    public async Task<WeChatUpdates> ReceiveAsync(WeChatAccount account, string cursor, CancellationToken ct)
    {
        var result = await CallAsync(account.BaseUrl, "getupdates", account.Token, new { get_updates_buf = cursor, base_info = BaseInfo }, true, ct);
        Check(result);
        var messages = new List<WeChatMessage>();
        if (result.TryGetProperty("msgs", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var item in items.EnumerateArray())
                if (ParseMessage(item, account) is { } message) messages.Add(message);
        return new(String(result, "get_updates_buf"), messages);
    }

    public async Task SendAsync(WeChatAccount account, string context, string content, string messageKey, CancellationToken ct)
    {
        if (WorkspaceProfile.IsDemonstration) content = WorkspaceProfile.TestTitle(content);
        if (context.Length == 0) throw new InvalidOperationException("请先用本人微信给机器人发一条消息，建立回复会话。");
        var result = await CallAsync(account.BaseUrl, "sendmessage", account.Token, new
        {
            msg = new { from_user_id = "", to_user_id = account.OwnerId, client_id = "maildesk-" + messageKey,
                        message_type = 2, message_state = 2, context_token = context,
                        item_list = new[] { new { type = 1, text_item = new { text = content } } } },
            base_info = BaseInfo
        }, false, ct);
        Check(result);
    }

    public static string TrustedOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.IdnHost.EndsWith(".weixin.qq.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("微信返回了未受信任的服务地址，连接已停止。");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private async Task<JsonElement> CallAsync(string origin, string path, string token, object? body, bool longPoll, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(longPoll ? TimeSpan.FromSeconds(42) : TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, TrustedOrigin(origin) + "/ilink/bot/" + path);
        request.Headers.TryAddWithoutValidation("iLink-App-Id", "bot");
        request.Headers.TryAddWithoutValidation("iLink-App-ClientVersion", "132106");
        if (body is not null)
        {
            // iLink rejects a chunked JSON request on some routes (HTTP 412).
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.TryAddWithoutValidation("AuthorizationType", "ilink_bot_token");
            var sequence = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)).ToString(CultureInfo.InvariantCulture);
            request.Headers.TryAddWithoutValidation("X-WECHAT-UIN", Convert.ToBase64String(Encoding.ASCII.GetBytes(sequence)));
        }
        if (token.Length > 0) request.Headers.Authorization = new("Bearer", token);
        using var response = await _client.SendAsync(request, timeout.Token);
        if (token.Length > 0 && response.StatusCode == HttpStatusCode.Unauthorized) throw new WeChatSessionExpiredException();
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: timeout.Token);
        if (result.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("微信响应格式无效。");
        return result;
    }

    private static void Check(JsonElement result)
    {
        var code = Integer(result, "errcode") ?? 0;
        var ret = Integer(result, "ret") ?? 0;
        if (code == -14 || ret == -14) throw new WeChatSessionExpiredException();
        if (code != 0 || ret != 0) throw new InvalidOperationException($"微信服务返回错误（{(code != 0 ? code : ret)}）。");
    }

    private static WeChatMessage? ParseMessage(JsonElement item, WeChatAccount account)
    {
        if (Integer(item, "message_type") != 1 || String(item, "from_user_id") != account.OwnerId ||
            String(item, "group_id").Length != 0 || Integer(item, "delete_time_ms") is > 0 ||
            (String(item, "to_user_id") is { Length: > 0 } recipient && recipient != account.BotId) ||
            !item.TryGetProperty("item_list", out var parts) || parts.ValueKind != JsonValueKind.Array) return null;
        var id = Integer(item, "message_id")?.ToString(CultureInfo.InvariantCulture) ?? String(item, "client_id");
        var context = String(item, "context_token");
        if (id.Length is < 1 or > 256 || context.Length is < 1 or > 4096 || Integer(item, "create_time_ms") is not (> 0 and <= 253402300799999) ) return null;
        var body = string.Join("\n", parts.EnumerateArray().Where(x => Integer(x, "type") == 1)
            .Select(x => x.TryGetProperty("text_item", out var text) ? String(text, "text") : "")).Trim();
        if (body.Length is < 1 or > ChatTaskInbox.MaximumMessageLength) return null;
        return new(id, body, context, DateTimeOffset.FromUnixTimeMilliseconds(Integer(item, "create_time_ms")!.Value));
    }

    private static string String(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static long? Integer(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
}
