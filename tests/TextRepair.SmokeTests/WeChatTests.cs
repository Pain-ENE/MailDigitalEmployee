using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Services;

static class WeChatTests
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    public static async Task RunAsync()
    {
        using var handler = new Fixture();
        using var http = new HttpClient(handler);
        var gateway = new WeChatGateway(http);
        var ct = CancellationToken.None;
        var qr = await gateway.StartBindingAsync("", ct);
        Check(qr.Content == "https://example.test/qr", "未返回二维码数据。");
        var binding = await gateway.PollBindingAsync("https://ilinkai.weixin.qq.com", qr.Ticket, "123456", ct);
        var account = binding.Account ?? throw new Exception("微信绑定未保留本人身份。");
        await gateway.NotifyAsync(account, ct);
        var updates = await gateway.ReceiveAsync(account, "old-cursor", ct);
        var inbound = updates.Messages.Single();
        Check(updates.Cursor == "next" && inbound.Text == "参加培训" && inbound.Id == "123", "本人消息或游标错误。");
        await gateway.SendAsync(account, inbound.Context, "已登记", "reply-id", ct);
        Check(handler.Calls == 5, "微信请求链路步骤有误。");
        handler.BindingStatusFixture = """{"ret":-123}""";
        try { await gateway.PollBindingAsync(account.BaseUrl, qr.Ticket, "123456", ct); throw new Exception("扫码状态接口的业务拒绝被误当成等待。"); }
        catch (InvalidOperationException ex) { Check(ex.Message.Contains("-123"), "扫码接口错误代码未保留。"); }
        try { await gateway.ReceiveAsync(account with { BaseUrl = "https://ilinkai.weixin.qq.com.example.test" }, "", ct); throw new Exception("凭据被发送到非微信地址。"); }
        catch (InvalidOperationException) { Check(handler.Calls == 6, "信任检查发生在请求之后。"); }
        var path = Path.Combine(Path.GetTempPath(), "MailDigitalEmployee-wechat-" + Guid.NewGuid().ToString("N"));
        var store = new WeChatConnectionStore(path);
        var connection = new WeChatConnection(account, DateTimeOffset.UtcNow, updates.Cursor, inbound.Context) { Received = ["hash"] };
        await store.SaveAsync(connection, ct);
        var stored = await store.ReadAsync(ct);
        Check(stored?.Account == account && stored.Cursor == "next" && stored.Received.SequenceEqual(["hash"]), "重启后微信绑定或游标丢失。");
        Check(!Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(path, "wechat-connection.bin"), ct)).Contains(account.Token), "微信凭据以明文存储。");
        await store.SaveAsync(null, ct);
        Check(await store.ReadAsync(ct) is null, "清除本机微信绑定失败。");
        Console.WriteLine("1.17 微信模拟通过：扫码、验证码、游标、本人过滤、回复上下文、加密持久化与可信域验证。");
    }

    private sealed class Fixture : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? BindingStatusFixture { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var path = request.RequestUri!.PathAndQuery;
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            string json;
            if (path.Contains("get_bot_qrcode", StringComparison.Ordinal))
            {
                Check(request.Method == HttpMethod.Post && request.Headers.Authorization is null && doc.RootElement.GetProperty("local_token_list").GetArrayLength() == 0, "微信二维码请求携带了错误的认证。");
                Check(request.Content?.Headers.ContentLength == Encoding.UTF8.GetByteCount(body) && request.Content.Headers.ContentType?.ToString() == "application/json", "微信扫码请求缺少固定长度 JSON 请求体。");
                json = """{"qrcode":"opaque","qrcode_img_content":"https://example.test/qr"}""";
            }
            else if (path.Contains("get_qrcode_status", StringComparison.Ordinal))
            {
                Check(request.Method == HttpMethod.Get && path.EndsWith("qrcode=opaque&verify_code=123456", StringComparison.Ordinal), "微信扫码状态没有发送正确验证码。");
                json = BindingStatusFixture ?? """{"status":"confirmed","bot_token":"dummy-weixin-token","ilink_bot_id":"bot","ilink_user_id":"owner","baseurl":"https://ilinkai.weixin.qq.com"}""";
            }
            else
            {
                Check(request.Headers.Authorization?.Parameter == "dummy-weixin-token", "微信机器人请求未用扫码授权。");
                if (path.EndsWith("getupdates", StringComparison.Ordinal))
                {
                    Check(doc.RootElement.GetProperty("get_updates_buf").GetString() == "old-cursor", "微信长轮询未发送游标。");
                    json = """
                    {"ret":0,"get_updates_buf":"next","msgs":[
                      {"message_id":123,"from_user_id":"owner","to_user_id":"bot","message_type":1,"create_time_ms":1794800000000,"context_token":"room","item_list":[{"type":1,"text_item":{"text":"参加培训"}}]},
                      {"message_id":124,"from_user_id":"owner","group_id":"group","message_type":1,"create_time_ms":1794800000000,"context_token":"group","item_list":[{"type":1,"text_item":{"text":"不要接受群消息"}}]},
                      {"message_id":125,"from_user_id":"other","message_type":1,"create_time_ms":1794800000000,"context_token":"other","item_list":[{"type":1,"text_item":{"text":"不要接受未绑定账号"}}]}
                    ]}
                    """;
                }
                else
                {
                    if (path.EndsWith("sendmessage", StringComparison.Ordinal))
                    {
                        var msg = doc.RootElement.GetProperty("msg");
                        Check(msg.GetProperty("to_user_id").GetString() == "owner" && msg.GetProperty("context_token").GetString() == "room", "微信回复绑定到了错误的会话。");
                    }
                    json = """{"ret":0}""";
                }
            }
            var mediaType = path.Contains("get_bot_qrcode", StringComparison.Ordinal) ? "application/octet-stream" : "application/json";
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, mediaType) };
        }
    }
}
