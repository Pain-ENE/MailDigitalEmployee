using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Channels;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

static class BotConnectionTests
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static async Task RunAsync()
    {
        foreach (var prefix in new[] { "绑定", "绑定 ", "绑定：", "绑定: ", " 绑定\t" })
        {
            var binding = new QqBinding(); var now = DateTimeOffset.UtcNow; var code = binding.Create(now);
            Check(binding.TryConsume(prefix + code, now) && !binding.TryConsume(prefix + code, now), "绑定格式兼容或一次性保护失败。");
        }
        Check(BotReconnectPolicy.Delay(1).TotalSeconds == 5 && BotReconnectPolicy.Delay(2).TotalSeconds == 10 && BotReconnectPolicy.Delay(99).TotalSeconds == 60, "重连退避无界。");
        await TestQqAsync(false); await TestQqAsync(true); await TestQuantumAsync();
        Console.WriteLine("1.13.3连接回归通过：QQ连续6次断线恢复、Resume携带会话与最新序列、失效回退Identify、量子超过3次失败后恢复、退避封顶、停用终止、不新增消息发送、绑定空格/冒号兼容及一次性。模拟时间与连接，不等同30分钟真实网络观察。");
    }
    private static async Task TestQqAsync(bool invalidResume)
    {
        using var handler = new AuthHandler(); using var http = new HttpClient(handler);
        using var api = new QqBotApi(new() { Enabled = true, AppId = "12345678", AppSecret = "fake" }, http);
        var sockets = new ConcurrentQueue<QqSocket>(); var signals = Channel.CreateUnbounded<bool>();
        var delays = new ConcurrentQueue<TimeSpan>();
        var policy = new BotReconnectPolicy((delay, ct) => { ct.ThrowIfCancellationRequested(); delays.Enqueue(delay); return Task.CompletedTask; });
        var created = 0;
        QqSocket Factory() { var index = Interlocked.Increment(ref created); var socket = new QqSocket(index, invalidResume && index == 2); sockets.Enqueue(socket); return socket; }
        await using var gateway = new QqGateway(api, Factory, policy);
        gateway.Status += text => { if (text is "QQ 已连接" or "QQ 会话已恢复") signals.Writer.TryWrite(true); };
        await gateway.StartAsync(CancellationToken.None); await signals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        for (var i = 0; i < (invalidResume ? 1 : 6); i++)
        {
            var before = sockets.Last(); var sequence = 200 + i;
            before.Inject(JsonSerializer.Serialize(new { op = 0, s = sequence, t = "IGNORED_EVENT", d = new { } }));
            before.Inject("{\"op\":7}");
            await signals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            var after = sockets.Last();
            using var request = JsonDocument.Parse(after.Authentication!);
            if (invalidResume)
                Check(request.RootElement.GetProperty("op").GetInt32() == 2 && created == 3, "Resume被拒绝后没有回退重新登录。");
            else
            {
                Check(request.RootElement.GetProperty("op").GetInt32() == 6, "断线后重复Identify而未恢复会话。");
                Check(request.RootElement.GetProperty("d").GetProperty("session_id").GetString() == "fake-session" && request.RootElement.GetProperty("d").GetProperty("seq").GetInt64() == sequence, "恢复会话ID或最新序列丢失。");
            }
            Check(gateway.Connected, "恢复事件没有更新连接状态。");
        }
        Check(handler.Tokens == 1 && handler.Messages == 0 && delays.All(x => x.TotalSeconds <= 60), "恢复导致令牌风暴或业务消息外发。");
        await gateway.StopAsync(); var stopped = created; await Task.Delay(20);
        Check(created == stopped && !gateway.Connected, "停用后仍建立新连接。");
    }
    private static async Task TestQuantumAsync()
    {
        using var handler = new AuthHandler(); using var http = new HttpClient(handler);
        using var api = new QuantumImApi(new() { Enabled = true, AppId = "fake-client", AppSecret = "fake" }, http);
        var created = 0; QuantumSocket? active = null; var signals = Channel.CreateUnbounded<bool>();
        var policy = new BotReconnectPolicy((_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        IQuantumSocket Factory() => active = new QuantumSocket(Interlocked.Increment(ref created) <= 5);
        await using var gateway = new QuantumGateway(api, "fake-client", Factory, policy);
        gateway.Status += text => { if (text.StartsWith("量子密信已连接")) signals.Writer.TryWrite(true); };
        await gateway.StartAsync(CancellationToken.None); await signals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Check(created == 6 && gateway.Connected, "量子失败3次后仍停止自动恢复。");
        active!.Disconnect(); await signals.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Check(created == 7 && gateway.Connected && handler.Tokens == 1 && handler.Messages == 0, "量子断线恢复或Token缓存失败。");
        await gateway.StopAsync(); var stopped = created; await Task.Delay(20);
        Check(created == stopped && !gateway.Connected, "量子停用后仍自动重连。");
    }
    private sealed class AuthHandler : HttpMessageHandler
    {
        public int Tokens, Messages;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("getAppAccessToken") || path.EndsWith("/auth/token")) { Interlocked.Increment(ref Tokens); return Json("{\"access_token\":\"fake-token\",\"expires_in\":7200}"); }
            if (path == "/gateway") return Json("{\"url\":\"wss://api.bot.qq.com/websocket/\"}");
            Interlocked.Increment(ref Messages); throw new Exception("连接测试不得发业务消息。");
        }
        private static Task<HttpResponseMessage> Json(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
    private sealed class QqSocket(int index, bool invalidResume) : IQqGatewaySocket
    {
        private readonly Channel<string> _frames = Channel.CreateUnbounded<string>();
        public string? Authentication;
        public void Inject(string json) => _frames.Writer.TryWrite(json);
        public Task ConnectAsync(Uri uri, CancellationToken ct) { Inject("{\"op\":10,\"d\":{\"heartbeat_interval\":1000}}"); return Task.CompletedTask; }
        public Task SendAsync(string json, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(json); var op = doc.RootElement.GetProperty("op").GetInt32();
            if (op is 2 or 6)
            {
                Authentication = json;
                if (op == 6 && invalidResume) Inject("{\"op\":9,\"d\":false}");
                else Inject(JsonSerializer.Serialize(new { op = 0, s = index, t = op == 2 ? "READY" : "RESUMED", d = new { session_id = "fake-session" } }));
            }
            if (op == 1) Inject("{\"op\":11}");
            return Task.CompletedTask;
        }
        public async Task<string?> ReceiveAsync(CancellationToken ct) => await _frames.Reader.ReadAsync(ct);
        public void Abort() => _frames.Writer.TryComplete();
        public void Dispose() => Abort();
    }
    private sealed class QuantumSocket(bool fail) : IQuantumSocket
    {
        private readonly Channel<string?> _frames = Channel.CreateUnbounded<string?>();
        public void Disconnect() => _frames.Writer.TryWrite(null);
        public Task ConnectAsync(string token, string appId, CancellationToken ct) => fail ? Task.FromException(new IOException("simulated")) : Task.CompletedTask;
        public async Task<string?> ReceiveAsync(CancellationToken ct) => await _frames.Reader.ReadAsync(ct);
        public void Abort() => _frames.Writer.TryComplete();
        public void Dispose() => Abort();
    }
}
