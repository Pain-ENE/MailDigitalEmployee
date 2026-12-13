using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MailDigitalEmployee.App.Services;

public interface IQqGatewaySocket : IDisposable
{
    Task ConnectAsync(Uri uri, CancellationToken ct);
    Task SendAsync(string json, CancellationToken ct);
    Task<string?> ReceiveAsync(CancellationToken ct);
    void Abort();
}

public sealed class QqGatewaySocket : IQqGatewaySocket
{
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    public Task ConnectAsync(Uri uri, CancellationToken ct) => _socket.ConnectAsync(uri, ct);
    public async Task SendAsync(string json, CancellationToken ct)
    {
        await _send.WaitAsync(ct);
        try { await _socket.SendAsync(Encoding.UTF8.GetBytes(json).AsMemory(), WebSocketMessageType.Text, true, ct); }
        finally { _send.Release(); }
    }
    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        using var memory = new MemoryStream(); var buffer = new byte[8192];
        while (true)
        {
            var frame = await _socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (frame.MessageType == WebSocketMessageType.Close) throw new BotSocketClosedException(_socket.CloseStatus is { } status ? (int)status : null);
            if (frame.MessageType != WebSocketMessageType.Text || memory.Length + frame.Count > 256_000)
                throw new InvalidDataException("QQ 网关消息类型或长度无效。");
            memory.Write(buffer, 0, frame.Count);
            if (frame.EndOfMessage) return Encoding.UTF8.GetString(memory.ToArray());
        }
    }
    public void Abort() => _socket.Abort();
    public void Dispose() => _socket.Dispose();
}

public sealed record QqIncomingMessage(string Id, string Owner, string Text, DateTimeOffset Timestamp);

// Desktop outgoing-only connection: does not expose a listening port or require a public callback server.
public sealed class QqGateway(QqBotApi api, Func<IQqGatewaySocket>? socketFactory = null, BotReconnectPolicy? reconnect = null) : IAsyncDisposable
{
    private CancellationTokenSource? _stop;
    private Task? _run;
    private IQqGatewaySocket? _socket;
    private long _sequence;
    private int _awaitingAck;
    private string _sessionId = "";
    private int _invalidSessions;
    private sealed class InvalidSessionException : IOException { }
    public bool Connected { get; private set; }
    public event Action<string>? Status;
    public Func<QqIncomingMessage, CancellationToken, Task>? MessageReceived { get; set; }
    public async Task StartAsync(CancellationToken lifetime)
    {
        await StopAsync();
        _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var token = _stop.Token;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _run = Task.Run(() => RunAsync(ready, token));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(25), lifetime);
    }
    private async Task RunAsync(TaskCompletionSource ready, CancellationToken ct)
    {
        var failures = 0; var policy = reconnect ?? new();
        while (!ct.IsCancellationRequested)
        {
            var began = DateTimeOffset.UtcNow; var reason = "连接中断";
            try { await ConnectOnceAsync(ready, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (InvalidSessionException)
            {
                _sessionId = ""; _sequence = 0;
                if (++_invalidSessions >= 2)
                {
                    var error = new QqApiException(9, false, "QQ 连续拒绝登录会话，已暂停重连；请检查事件权限、IP白名单，以及是否有其他设备连接同一机器人。");
                    Status?.Invoke(error.Message); ready.TrySetException(error); return;
                }
                reason = "会话已失效，将重新登录";
            }
            catch (QqApiException ex) when (!BotReconnectPolicy.RetryAuthentication(ex))
            { Status?.Invoke(ex.Message); ready.TrySetException(ex); return; }
            catch (BotSocketClosedException ex) { reason = ex.Message; }
            catch { reason = "网络或心跳中断"; }
            finally { Connected = false; _socket?.Dispose(); _socket = null; }
            if (ct.IsCancellationRequested) break;
            if (DateTimeOffset.UtcNow - began >= TimeSpan.FromMinutes(2)) failures = 0;
            failures = Math.Min(failures + 1, 10);
            Status?.Invoke($"QQ {reason}；{BotReconnectPolicy.Delay(failures).TotalSeconds:0}秒后自动" + (_sessionId.Length > 0 ? "恢复会话。" : "重连。"));
            try { await policy.WaitAsync(failures, ct); } catch (OperationCanceledException) { break; }
        }
        ready.TrySetCanceled(ct);
    }
    private async Task ConnectOnceAsync(TaskCompletionSource ready, CancellationToken ct)
    {
        Status?.Invoke("正在连接 QQ…");
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var socket = socketFactory?.Invoke() ?? new QqGatewaySocket(); _socket = socket;
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            await socket.ConnectAsync(await api.GatewayAsync(connectTimeout.Token), connectTimeout.Token);
        }
        string? helloText;
        using (var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        { helloTimeout.CancelAfter(TimeSpan.FromSeconds(15)); helloText = await socket.ReceiveAsync(helloTimeout.Token); }
        using var hello = JsonDocument.Parse(helloText ?? throw new IOException());
        if (hello.RootElement.GetProperty("op").GetInt32() != 10) throw new InvalidDataException();
        var heartbeat = Math.Clamp(hello.RootElement.GetProperty("d").GetProperty("heartbeat_interval").GetInt32(), 1000, 120000);
        _awaitingAck = 0;
        var token = "QQBot " + await api.TokenAsync(ct);
        if (_sessionId.Length > 0)
            await socket.SendAsync(JsonSerializer.Serialize(new { op = 6, d = new { token, session_id = _sessionId, seq = Interlocked.Read(ref _sequence) } }), ct);
        else
        {
            _sequence = 0;
            await socket.SendAsync(JsonSerializer.Serialize(new { op = 2, d = new { token, intents = 1 << 25, shard = new[] { 0, 1 } } }), ct);
        }
        session.CancelAfter(TimeSpan.FromSeconds(20));
        // Business replies may render/upload multiple pages. Never block reception of heartbeat ACKs.
        var inbox = Channel.CreateBounded<QqIncomingMessage>(new BoundedChannelOptions(16) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
        var pump = ReceiveLoopAsync(socket, ready, inbox.Writer, () => session.CancelAfter(Timeout.InfiniteTimeSpan), session.Token);
        var beat = HeartbeatAsync(socket, heartbeat, session.Token);
        var business = ProcessMessagesAsync(inbox.Reader, session.Token);
        try { await await Task.WhenAny(pump, beat, business); }
        finally
        {
            session.Cancel(); inbox.Writer.TryComplete(); socket.Abort();
            try { await Task.WhenAll(pump, beat, business); } catch { /* The first failure is handled by RunAsync. */ }
        }
    }
    private async Task HeartbeatAsync(IQqGatewaySocket socket, int milliseconds, CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(milliseconds, ct);
            if (Interlocked.Exchange(ref _awaitingAck, 1) != 0) throw new IOException("QQ 心跳未确认。");
            await SendHeartbeatAsync(socket, ct);
        }
    }
    private Task SendHeartbeatAsync(IQqGatewaySocket socket, CancellationToken ct)
        => socket.SendAsync(JsonSerializer.Serialize(new { op = 1, d = _sequence == 0 ? (long?)null : Interlocked.Read(ref _sequence) }), ct);
    private async Task ReceiveLoopAsync(IQqGatewaySocket socket, TaskCompletionSource ready, ChannelWriter<QqIncomingMessage> inbox, Action authenticated, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var json = await socket.ReceiveAsync(ct) ?? throw new IOException();
            using var message = JsonDocument.Parse(json); var root = message.RootElement;
            if (root.TryGetProperty("s", out var sequence) && sequence.TryGetInt64(out var s)) Interlocked.Exchange(ref _sequence, s);
            var op = root.GetProperty("op").GetInt32();
            if (op == 11) { Interlocked.Exchange(ref _awaitingAck, 0); continue; }
            if (op == 1) { await SendHeartbeatAsync(socket, ct); continue; }
            if (op == 7) throw new IOException();
            if (op == 9) throw new InvalidSessionException();
            if (op != 0 || !root.TryGetProperty("t", out var type)) continue;
            if (type.GetString() is "READY" or "RESUMED")
            {
                if (type.GetString() == "READY" && root.TryGetProperty("d", out var details) && details.ValueKind == JsonValueKind.Object
                    && details.TryGetProperty("session_id", out var sessionId) && sessionId.ValueKind == JsonValueKind.String)
                {
                    var id = sessionId.GetString() ?? "";
                    if (id.Length > 256 || id.Any(char.IsControl)) throw new InvalidDataException();
                    _sessionId = id;
                }
                authenticated(); _invalidSessions = 0; Connected = true;
                Status?.Invoke(type.GetString() == "RESUMED" ? "QQ 会话已恢复" : "QQ 已连接"); ready.TrySetResult(); continue;
            }
            if (TryReadIncoming(root) is { } incoming && !inbox.TryWrite(incoming))
                Status?.Invoke("QQ 查询队列已满，本次未处理；请稍后重新发送查询。");
        }
    }
    private async Task ProcessMessagesAsync(ChannelReader<QqIncomingMessage> inbox, CancellationToken ct)
    {
        await foreach (var incoming in inbox.ReadAllAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (MessageReceived is not { } handler) continue;
            try { await handler(incoming, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { Status?.Invoke("QQ 消息处理未完成，请在通知记录中检查。"); }
        }
    }
    public static QqIncomingMessage? TryReadIncoming(JsonElement root)
    {
        if (!root.TryGetProperty("t", out var t) || t.GetString() != "C2C_MESSAGE_CREATE" || !root.TryGetProperty("d", out var d)) return null;
        if (d.TryGetProperty("message_type", out var mt) && mt.GetInt32() != 0) return null;
        if (d.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array && attachments.GetArrayLength() > 0) return null;
        if (!d.TryGetProperty("author", out var author) || !author.TryGetProperty("user_openid", out var owner)
            || !d.TryGetProperty("id", out var id) || !d.TryGetProperty("content", out var content)
            || !d.TryGetProperty("timestamp", out var time) || !DateTimeOffset.TryParse(time.GetString(), out var timestamp)) return null;
        var ownerId = owner.GetString() ?? ""; var messageId = id.GetString() ?? ""; var text = content.GetString() ?? "";
        if (ownerId.Length is < 8 or > 128 || messageId.Length is < 1 or > 512 || text.Length > ChatTaskInbox.MaximumMessageLength) return null;
        return new(messageId, ownerId, text.Trim(), timestamp);
    }
    public async Task StopAsync()
    {
        _stop?.Cancel(); _socket?.Abort();
        if (_run is { } run) try { await run; } catch { }
        _stop?.Dispose(); _stop = null; _run = null; _sessionId = ""; _invalidSessions = 0; _sequence = 0; Connected = false;
    }
    public ValueTask DisposeAsync() => new(StopAsync());
}
