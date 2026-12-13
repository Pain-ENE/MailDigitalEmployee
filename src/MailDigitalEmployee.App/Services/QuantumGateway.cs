using System.IO;
using System.Net.WebSockets;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MailDigitalEmployee.App.Services;

public interface IQuantumSocket : IDisposable
{
    Task ConnectAsync(string token, string appId, CancellationToken ct);
    Task<string?> ReceiveAsync(CancellationToken ct);
    void Abort();
}
public sealed class QuantumSocket : IQuantumSocket
{
    private readonly ClientWebSocket _socket = new();
    private readonly HttpMessageInvoker _http = new(new SocketsHttpHandler { AllowAutoRedirect = false });
    public Task ConnectAsync(string token, string appId, CancellationToken ct)
    {
        _socket.Options.SetRequestHeader("Authorization", token);
        _socket.Options.SetRequestHeader("X-App-ID", appId);
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        _socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
        return _socket.ConnectAsync(QuantumImApi.GatewayUrl, _http, ct);
    }
    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        using var memory = new MemoryStream(); var buffer = new byte[8192];
        while (true)
        {
            var frame = await _socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (frame.MessageType == WebSocketMessageType.Close) throw new BotSocketClosedException(_socket.CloseStatus is { } status ? (int)status : null);
            if (frame.MessageType != WebSocketMessageType.Text || memory.Length + frame.Count > 128_000) throw new InvalidDataException("量子密信消息类型或大小无效。");
            memory.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage) return new UTF8Encoding(false, true).GetString(memory.ToArray());
        }
    }
    public void Abort() => _socket.Abort();
    public void Dispose() { _socket.Dispose(); _http.Dispose(); }
}

public sealed record QuantumIncomingMessage(string Id, string Owner, string Text)
{
    public string ApplicationId { get; init; } = "";
}

public static class QuantumFrameParser
{
    public static QuantumIncomingMessage? Parse(string frame, string token, string appId, DateTimeOffset now, bool authenticatedChannel = false, Action<string>? rejected = null)
    {
        QuantumIncomingMessage? Reject(string code) { rejected?.Invoke(code); return null; }
        if (frame.Length > 128_000) return Reject("oversized");
        try
        {
            using var json = JsonDocument.Parse(frame, new JsonDocumentOptions { MaxDepth = 16 });
            var root = json.RootElement;
            if (!root.TryGetProperty("data", out var payload)) return Reject("data");
            if (payload.ValueKind != JsonValueKind.String) return Reject("data-format");
            var data = payload.GetString()!;
            if (data.Length is 0 or > 64_000) return Reject("data-format");
            var timestamp = root.TryGetProperty("X-CTQ-Timestamp", out var time) && time.ValueKind is JsonValueKind.Number or JsonValueKind.String ? time.ToString() : "";
            var nonce = root.TryGetProperty("X-CTQ-Nonce", out var nonceValue) && nonceValue.ValueKind is JsonValueKind.Number or JsonValueKind.String ? nonceValue.ToString() : "";
            if (root.TryGetProperty("X-CTQ-Timestamp", out time) && time.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null)) return Reject("signature-format");
            if (root.TryGetProperty("X-CTQ-Nonce", out nonceValue) && nonceValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null)) return Reject("signature-format");
            var signature = QuantumImApi.Text(root, "X-CTQ-Signature");
            var hasSignature = root.TryGetProperty("X-CTQ-Signature", out var signatureValue);
            if (hasSignature && signatureValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return Reject("signature-format");
            var hasMetadata = root.TryGetProperty("X-CTQ-Timestamp", out _) || root.TryGetProperty("X-CTQ-Nonce", out _) || hasSignature;
            // The published client treats a missing/empty signature as an unsigned WSS envelope.
            // Permit that only on the fixed authenticated gateway, never as a parser fallback for
            // a nonempty invalid signature. Timestamp is an opaque HMAC input in that protocol.
            if (signature.Length > 0)
            {
                if (nonce.Length is < 1 or > 256 || timestamp.Length is < 1 or > 128 || timestamp.Any(char.IsControl) || nonce.Any(char.IsControl) || signature.Length != 64) return Reject("signature-format");
                if (long.TryParse(timestamp, out var epoch))
                {
                    var sent = epoch > 10_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(epoch) : DateTimeOffset.FromUnixTimeSeconds(epoch);
                    if ((now - sent).Duration() > TimeSpan.FromMinutes(4)) return Reject("timestamp");
                }
                var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(timestamp + nonce + data));
                if (!CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(signature))) return Reject("signature");
            }
            else if (hasMetadata && !authenticatedChannel) return Reject("unsigned-context");
            using var body = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 12 });
            var b = body.RootElement;
            if (!b.TryGetProperty("appId", out var a) || a.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)
                || QuantumImApi.Text(b, "eventType") != "callback:direct") return Reject("event");
            var application = a.ToString();
            // The published callback schema uses a numeric internal appId, while OAuth client_id
            // can be a UUID. Only the fixed, authenticated WSS gateway may use this mapping;
            // direct parser callers still require an exact match. Gateway pins it per session.
            var sameApplication = application == appId || (Guid.TryParse(application, out var incomingGuid) && Guid.TryParse(appId, out var clientGuid) && incomingGuid == clientGuid);
            var internalApplication = authenticatedChannel && !appId.All(char.IsAsciiDigit) && a.ValueKind == JsonValueKind.Number && a.TryGetInt64(out var numeric) && numeric > 0;
            if (!sameApplication && !internalApplication) return Reject("application");
            if (b.TryGetProperty("groupId", out var group) && group.ValueKind != JsonValueKind.Null && (group.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(group.GetString()))) return Reject("group");
            var owner = QuantumImApi.Text(b, "userId"); var id = QuantumImApi.Text(b, "msgUid");
            if (owner.Length is < 1 or > 128 || !owner.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') || id.Length is < 1 or > 256) return Reject("identity");
            // toUserId is not a verified bot identity. The platform may use the same account
            // namespace for both fields; do not discard a valid direct message on that guess.
            if (QuantumImApi.Text(b, "type") is not ("text" or "markdown")) return Reject("message-type");
            // Never interpret encrypted content as plaintext or fall back to a plaintext reply.
            if (b.TryGetProperty("extraContent", out var extra) && !HasNoEncryptionMetadata(extra)) return Reject("extra-content");
            if (!b.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object) return Reject("content-format");
            var text = QuantumImApi.Text(content, "content"); if (text.Length == 0) text = QuantumImApi.Text(content, "text");
            return text.Length is > 0 and <= ChatTaskInbox.MaximumMessageLength ? new(id, owner, text.Trim()) { ApplicationId = application } : Reject("content-length");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException) { return Reject("malformed"); }
    }

    private static bool HasNoEncryptionMetadata(JsonElement extra)
    {
        if (extra.ValueKind == JsonValueKind.Null) return true;
        if (extra.ValueKind != JsonValueKind.String) return false;
        var text = extra.GetString();
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (text.Length > 512) return false;
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 2 });
            // The published sender uses these fields as encryption parameters.
            // Accept empty placeholders only, rejecting nonempty and unknown metadata.
            return json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.EnumerateObject().All(p =>
                    p.Name is "encryptMsg" or "sessionId" or "cryptoIv" &&
                    p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "");
        }
        catch (JsonException) { return false; }
    }
}

public sealed class QuantumGateway(QuantumImApi api, string appId, Func<IQuantumSocket>? socketFactory = null, BotReconnectPolicy? reconnect = null) : IAsyncDisposable
{
    private CancellationTokenSource? _stop;
    private Task? _run;
    private IQuantumSocket? _socket;
    public bool Connected { get; private set; }
    public event Action<string>? Status;
    public event Action<string>? ReceiveStatus;
    public Func<QuantumIncomingMessage, CancellationToken, Task>? MessageReceived { get; set; }
    public async Task StartAsync(CancellationToken lifetime)
    {
        await StopAsync();
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var ct = _stop.Token;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _run = Task.Run(() => RunAsync(ready, ct));
        // Startup feedback is bounded; transient failures keep recovering in the background.
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(25), lifetime);
    }
    private async Task RunAsync(TaskCompletionSource ready, CancellationToken ct)
    {
        var failures = 0; var policy = reconnect ?? new();
        while (!ct.IsCancellationRequested)
        {
            DateTimeOffset? connectedAt = null; var reason = "连接中断";
            try
            {
                Status?.Invoke("正在连接量子密信…");
                var token = await api.TokenAsync(ct);
                _socket = socketFactory?.Invoke() ?? new QuantumSocket();
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct); connect.CancelAfter(TimeSpan.FromSeconds(20));
                await _socket.ConnectAsync(token, appId, connect.Token);
                Connected = true; connectedAt = DateTimeOffset.UtcNow; ready.TrySetResult(); Status?.Invoke("量子密信已连接 · 普通消息通道，非量子加密");
                // Keep receiving frames/pongs while a report reply performs HTTP work. Bound the
                // business queue instead of blocking the WebSocket receive loop on a slow reply.
                using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var messages = Channel.CreateBounded<QuantumIncomingMessage>(new BoundedChannelOptions(8) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
                var consumer = Task.Run(async () =>
                {
                    await foreach (var message in messages.Reader.ReadAllAsync(session.Token))
                    if (MessageReceived is { } handler)
                        try { await handler(message, session.Token); }
                        catch (OperationCanceledException) when (session.IsCancellationRequested) { break; }
                        catch { Status?.Invoke("量子密信查询处理未完成，请在本机检查通知记录；未自动重发。"); }
                }, session.Token);
                try
                {
                    string? routedApplication = null; var lastRejected = DateTimeOffset.MinValue;
                    while (!ct.IsCancellationRequested)
                    {
                        var frame = await _socket.ReceiveAsync(ct); if (frame is null) throw new BotSocketClosedException(null);
                        var message = QuantumFrameParser.Parse(frame, token, appId, DateTimeOffset.UtcNow, authenticatedChannel: true, rejected: code =>
                        {
                            if (code == "data" || DateTimeOffset.UtcNow - lastRejected < TimeSpan.FromSeconds(10)) return;
                            lastRejected = DateTimeOffset.UtcNow;
                            ReceiveStatus?.Invoke("收到消息但未处理：" + (code switch
                            {
                                "timestamp" => "消息时间与本机相差过大，请检查Windows时间。",
                                "signature" or "signature-format" => "签名校验未通过，请重新连接后再试。",
                                "extra-content" => "检测到加密参数或未知附加信息，请从客户端选择普通消息。",
                                _ => "事件格式不兼容（" + code + "），请保留此提示用于排查。"
                            }));
                        });
                        if (message is not null)
                        {
                            if (routedApplication is not null && message.ApplicationId != routedApplication)
                            {
                                ReceiveStatus?.Invoke("事件所属助理与当前连接不符。");
                                continue;
                            }
                            routedApplication ??= message.ApplicationId;
                        }
                        if (message is not null && !messages.Writer.TryWrite(message)) ReceiveStatus?.Invoke("收到消息，当前处理队列已满，请稍后再试。");
                    }
                }
                finally { session.Cancel(); messages.Writer.TryComplete(); try { await consumer; } catch (OperationCanceledException) { } }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (NotificationApiException ex) when (!BotReconnectPolicy.RetryAuthentication(ex)) { ready.TrySetException(ex); Status?.Invoke(ex.Message); return; }
            catch (BotSocketClosedException ex) { reason = ex.Message; }
            catch { reason = "网络或事件连接暂不可用"; }
            finally { Connected = false; _socket?.Dispose(); _socket = null; }
            if (ct.IsCancellationRequested) break;
            if (connectedAt is { } since && DateTimeOffset.UtcNow - since >= TimeSpan.FromMinutes(2)) failures = 0;
            failures = Math.Min(failures + 1, 10);
            Status?.Invoke($"量子密信{reason}；{BotReconnectPolicy.Delay(failures).TotalSeconds:0}秒后自动重连。不会重发已确认或结果未知的通知。");
            try { await policy.WaitAsync(failures, ct); } catch (OperationCanceledException) { break; }
        }
        ready.TrySetCanceled(ct);
    }
    public async Task StopAsync()
    {
        _stop?.Cancel(); _socket?.Abort();
        if (_run is not null) try { await _run; } catch (OperationCanceledException) { }
        _stop?.Dispose(); _stop = null; _run = null; Connected = false;
    }
    public ValueTask DisposeAsync() => new(StopAsync());
}
