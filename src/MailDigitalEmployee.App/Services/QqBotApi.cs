using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class QqApiException(int code, bool retryable, string description) : NotificationApiException(code, retryable, description);

public sealed class QqBotApi : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly QqNotificationSettings _settings;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string _token = "";
    private DateTimeOffset _expires;
    public QqBotApi(QqNotificationSettings settings, HttpClient? http = null)
    {
        _settings = settings;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
    }
    public static void Validate(QqNotificationSettings settings)
    {
        if (settings.AppId.Length is < 4 or > 32 || !settings.AppId.All(char.IsAsciiDigit) || string.IsNullOrWhiteSpace(settings.AppSecret))
            throw new InvalidOperationException("填写 QQ 开放平台的 AppID 和 AppSecret。不要填写 QQ 号或 QQ 密码。");
    }
    public async Task<string> TokenAsync(CancellationToken ct)
    {
        Validate(_settings);
        await _tokenGate.WaitAsync(ct);
        try
        {
            if (_token.Length > 0 && DateTimeOffset.UtcNow < _expires) return _token;
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.bot.qq.com/app/getAppAccessToken")
            { Content = JsonContent.Create(new { appId = _settings.AppId, clientSecret = _settings.AppSecret }) };
            using var result = await JsonAsync(request, ct);
            var root = result.RootElement;
            _token = root.TryGetProperty("access_token", out var token) ? token.GetString() ?? "" : "";
            if (_token.Length == 0) throw new QqApiException(0, false, "QQ 未返回访问凭证，请检查机器人状态与凭据。");
            var seconds = root.TryGetProperty("expires_in", out var expiry) && int.TryParse(expiry.ToString(), out var value) ? value : 300;
            _expires = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds - 50, 1, 7150));
            return _token;
        }
        finally { _tokenGate.Release(); }
    }
    public async Task<Uri> GatewayAsync(CancellationToken ct)
    {
        using var request = await AuthorizedAsync(HttpMethod.Get, "/gateway", ct);
        using var result = await JsonAsync(request, ct);
        if (!result.RootElement.TryGetProperty("url", out var url) || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) || !IsTrustedGateway(uri))
            throw new QqApiException(0, false, "QQ 返回了不受信任的网关地址，已停止连接。");
        return uri;
    }
    public static bool IsTrustedGateway(Uri uri) => uri.Scheme == "wss" && uri.Port == 443 && string.IsNullOrEmpty(uri.UserInfo)
        && (uri.Host.Equals("api.bot.qq.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("api.sgroup.qq.com", StringComparison.OrdinalIgnoreCase));
    public async Task SendTextAsync(string owner, string text, string? replyId, CancellationToken ct)
    {
        if (WorkspaceProfile.IsDemonstration) text = WorkspaceProfile.TestTitle(text);
        if (owner.Length is < 8 or > 128 || !owner.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new InvalidOperationException("请先在 QQ 中完成本人绑定。");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 1800) throw new InvalidOperationException("通知内容为空或超过长度限制。");
        using var request = await AuthorizedAsync(HttpMethod.Post, "/v2/users/" + Uri.EscapeDataString(owner) + "/messages", ct);
        request.Content = replyId is null ? JsonContent.Create(new { msg_type = 0, content = text })
            : JsonContent.Create(new { msg_type = 0, content = text, msg_id = replyId, msg_seq = 1 });
        using var result = await JsonAsync(request, ct);
        if (!result.RootElement.TryGetProperty("id", out var id) || string.IsNullOrEmpty(id.GetString()))
            throw new QqApiException(0, false, "QQ 没有返回消息 ID，结果未确认；为避免重复通知，已停止自动重试。");
    }
    private async Task<HttpRequestMessage> AuthorizedAsync(HttpMethod method, string path, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, "https://api.bot.qq.com" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("QQBot", await TokenAsync(ct));
        return request;
    }
    public Task SendMarkdownAsync(string owner, string markdown, string? replyId, int sequence, CancellationToken ct)
    {
        if (WorkspaceProfile.IsDemonstration) markdown = WorkspaceProfile.TestTitle(markdown);
        if (string.IsNullOrWhiteSpace(markdown) || markdown.Length > 1700) throw new InvalidOperationException("Markdown 消息超过长度限制。");
        object payload = replyId is null ? new { msg_type = 2, markdown = new { content = markdown } }
            : new { msg_type = 2, markdown = new { content = markdown }, msg_id = replyId, msg_seq = sequence };
        return SendPayloadAsync(owner, payload, ct);
    }
    public async Task<string> UploadLocalAsync(string owner, byte[] data, bool image, string name, CancellationToken ct)
    {
        ValidateOwner(owner);
        if (data.Length is < 1 or > 4_000_000) throw new InvalidOperationException("本地文件需小于4MB，请缩小报告范围。");
        if (name.Length > 120 || name.Any(c => char.IsControl(c) || c is '/' or '\\' or ':')) throw new InvalidOperationException("报告文件名无效。");
        using var request = await AuthorizedAsync(HttpMethod.Post, "/v2/users/" + Uri.EscapeDataString(owner) + "/files", ct);
        // Official local binary path: no public URL, no external storage service, never auto-send during upload.
        request.Content = JsonContent.Create(new { file_type = image ? 1 : 4, file_name = name, file_data = Convert.ToBase64String(data), srv_send_msg = false });
        using var result = await JsonAsync(request, ct);
        var fileInfo = result.RootElement.TryGetProperty("file_info", out var value) ? value.GetString() : null;
        if (string.IsNullOrEmpty(fileInfo) || fileInfo.Length > 64_000) throw new QqApiException(0, false, "QQ 未返回有效的上传凭据，未发送报告。");
        return fileInfo;
    }
    public Task SendMediaAsync(string owner, string fileInfo, string? replyId, int sequence, CancellationToken ct)
    {
        object payload = replyId is null ? new { msg_type = 7, media = new { file_info = fileInfo } }
            : new { msg_type = 7, media = new { file_info = fileInfo }, msg_id = replyId, msg_seq = sequence };
        return SendPayloadAsync(owner, payload, ct);
    }
    private static void ValidateOwner(string owner)
    {
        if (owner.Length is < 8 or > 128 || !owner.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) throw new InvalidOperationException("请先在 QQ 中完成本人绑定。");
    }
    private async Task SendPayloadAsync(string owner, object payload, CancellationToken ct)
    {
        ValidateOwner(owner);
        using var request = await AuthorizedAsync(HttpMethod.Post, "/v2/users/" + Uri.EscapeDataString(owner) + "/messages", ct);
        request.Content = JsonContent.Create(payload);
        using var result = await JsonAsync(request, ct);
        if (!result.RootElement.TryGetProperty("id", out var id) || string.IsNullOrEmpty(id.GetString()))
            throw new QqApiException(0, false, "QQ 未确认消息结果，已停止自动重发。");
    }
    private async Task<JsonDocument> JsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        // Do not include raw platform responses, credentials, addresses or exception messages in logs.
        if ((int)response.StatusCode is >= 300 and < 400) throw new QqApiException((int)response.StatusCode, false, "QQ 接口发生重定向，已停止请求。");
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192]; int count;
        while ((count = await body.ReadAsync(chunk, timeout.Token)) > 0)
        {
            if (buffer.Length + count > 256_000) throw new QqApiException(0, false, "QQ 响应过大，已停止读取。");
            buffer.Write(chunk, 0, count);
        }
        JsonDocument document;
        try { document = JsonDocument.Parse(buffer.ToArray()); }
        catch (JsonException) { throw new QqApiException((int)response.StatusCode, false, "QQ 响应格式无效，未确认发送结果。"); }
        var root = document.RootElement;
        var code = 0;
        foreach (var name in new[] { "err_code", "code" })
            if (root.TryGetProperty(name, out var field) && int.TryParse(field.ToString(), out var found) && found != 0) { code = found; break; }
        if (!response.IsSuccessStatusCode || code != 0)
        {
            document.Dispose();
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) { _token = ""; _expires = default; }
            var actual = code != 0 ? code : (int)response.StatusCode;
            // Only explicit rate-limit rejection may retry; ambiguous HTTP/network failures must not duplicate sends.
            throw new QqApiException(actual, actual is 429 or 40034100 or 100001, Describe(actual));
        }
        return document;
    }
    public static string Describe(int code) => code switch
    {
        100007 or 100016 or 10004 => $"QQ 凭据或机器人状态无效（{code}），请检查 AppID / AppSecret。",
        401 => "QQ 凭证已失效（401），请重新连接。",
        40034105 or 11253 => $"机器人没有发送权限（{code}），请检查开放平台权限。",
        40054004 => "尚未建立机器人好友关系（40054004），请先在 QQ 添加并绑定机器人。",
        40054013 => "本人 QQ 已拒收消息（40054013），请打开允许主动发送开关。",
        40034006 => "QQ 内容审核未通过（40034006），已停止重试。",
        429 or 40034100 or 100001 => $"QQ 发送频率受限（{code}），最多延后重试两次。",
        _ => $"QQ 请求未成功（{code}），请检查平台权限或网络后手动重试。",
    };
    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
