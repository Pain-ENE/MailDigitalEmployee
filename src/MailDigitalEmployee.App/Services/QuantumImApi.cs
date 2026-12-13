using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

// Protocol reference: liangzimixin 0.3.105. This is an independent C# client, not an OpenClaw plugin.
// No arbitrary endpoint, redirect, attachment URL or recipient can be supplied by a message/model.
public sealed class QuantumImApi : IDisposable
{
    public const string BaseUrl = "https://imtwo.zdxlz.com/open-apis/v1";
    public static readonly Uri GatewayUrl = new("wss://imtwo.zdxlz.com/open-apis/v1/events/stream");
    private readonly QuantumNotificationSettings _settings;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string _token = "";
    private DateTimeOffset _expiry;
    public QuantumImApi(QuantumNotificationSettings settings, HttpClient? http = null)
    {
        _settings = settings; _ownsHttp = http is null;
        _http = http ?? new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
    }
    public static void Validate(QuantumNotificationSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.AppId)) throw new InvalidOperationException("请填写量子密信 AppID。");
        // OAuth client_id is an opaque string, not the numeric application ID in callback data.
        // Bound it for header safety without rejecting UUIDs or other platform-issued identifiers.
        if (settings.AppId.Length > 256 || settings.AppId.Any(c => c < '!' || c > '~'))
            throw new InvalidOperationException("量子密信 AppID 请按平台原值填写，可包含字母和连字符；不要夹带空白、中文或换行，长度不能超过256个字符。");
        if (string.IsNullOrWhiteSpace(settings.AppSecret)) throw new InvalidOperationException("请填写量子密信 AppSecret。");
        if (settings.AppSecret.Length > 4096 || settings.AppSecret.Any(char.IsControl))
            throw new InvalidOperationException("量子密信 AppSecret 过长或夹带换行，请重新从平台复制密钥。");
    }
    public async Task<string> TokenAsync(CancellationToken ct)
    {
        Validate(_settings);
        await _tokenGate.WaitAsync(ct);
        try
        {
            if (_token.Length > 0 && DateTimeOffset.UtcNow < _expiry) return _token;
            using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/auth/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials", ["client_id"] = _settings.AppId,
                    ["client_secret"] = _settings.AppSecret, ["scope"] = "client_credentials refresh_token",
                }),
            };
            using var json = await ReadAsync(req, ct);
            var root = json.RootElement;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) root = data;
            var token = Text(root, "access_token");
            if (token.Length is < 1 or > 8192 || token.Any(char.IsControl)) throw Rejected("未返回有效访问凭证，请检查助理状态和凭据。");
            var seconds = root.TryGetProperty("expires_in", out var exp) && int.TryParse(exp.ToString(), out var s) ? s : 300;
            _token = token; _expiry = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds - 60, 1, 7200));
            return token;
        }
        finally { _tokenGate.Release(); }
    }
    public async Task SendAsync(string owner, string markdown, CancellationToken ct)
    {
        if (WorkspaceProfile.IsDemonstration) markdown = WorkspaceProfile.TestTitle(markdown);
        if (!_settings.Enabled || !_settings.AllowOrdinaryMessages) throw Rejected("未允许普通消息外发。普通消息仅使用 TLS 传输，不是量子加密。");
        if (owner.Length is < 1 or > 128 || !owner.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) throw Rejected("本人接收标识无效，请重新绑定。");
        if (string.IsNullOrWhiteSpace(markdown) || markdown.Length > 9000) throw new InvalidOperationException("消息为空或超出单条发送上限。");
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/messages/v1/send")
        {
            Content = JsonContent.Create(new { receive_id = owner, msg_type = "markdown", content = JsonSerializer.Serialize(new { content = markdown }) }),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
        using var json = await ReadAsync(req, ct);
        var root = json.RootElement;
        var validCode = root.TryGetProperty("code", out var code) && int.TryParse(code.ToString(), out var n) && n is 0 or 200;
        var validSuccess = root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
        if ((root.TryGetProperty("success", out success) && success.ValueKind == JsonValueKind.False)
            || (root.TryGetProperty("code", out code) && !validCode) || (!validCode && !validSuccess))
            throw Rejected("平台未确认发送成功，请检查主动消息权限；原报告仍在本机。");
    }
    private async Task<JsonDocument> ReadAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) { _token = ""; _expiry = default; }
            // Never retry a send on HTTP errors: the server may have accepted it before the failure.
            throw new NotificationApiException((int)response.StatusCode, false, $"量子密信：接口返回 HTTP {(int)response.StatusCode}，请检查凭据、网络或平台权限；未自动重发消息。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var memory = new MemoryStream(); var buffer = new byte[4096]; int read;
        while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (memory.Length + read > 64_000) throw new InvalidDataException("量子密信响应超出安全上限。");
            memory.Write(buffer, 0, read);
        }
        return JsonDocument.Parse(memory.ToArray(), new JsonDocumentOptions { MaxDepth = 20 });
    }
    public static string Text(JsonElement root, string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
    public static NotificationApiException Rejected(string detail) => new(0, false, "量子密信：" + detail);
    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}
