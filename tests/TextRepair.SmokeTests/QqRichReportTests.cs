using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

static class QqRichReportTests
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "MailDigitalEmployee-rich-report-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var now = new DateTime(2026, 10, 26, 18, 0, 0);
        var period = WorkSummaryService.GetPeriod(WorkReportType.Weekly, DateOnly.FromDateTime(now));
        var tasks = new List<LocalTodoTask>
        {
            new() { Title = "完成培训材料", CompletedAt = new DateTimeOffset(2026,10,26,10,0,0,TimeSpan.FromHours(8)), Notes = "绝不外发邮件正文secret-body" },
            new() { Title = "确认季度业务清单", DueDate = now.Date },
            new() { Title = "secret敏感业务", DueDate = now.Date.AddDays(-1) },
            new() { Title = "[链接](https://evil.example.test/track) @所有人 <img>", DueDate = now.Date.AddDays(1) },
            new() { Title = "不应出现的删除任务", DeletedAt = DateTimeOffset.UtcNow }
        };
        var safe = new MailSafetySettings { SensitiveKeywords = ["secret"] };
        var counts = QqReportDocument.Build(period, tasks, now, false, safe);
        Check(counts.Completed == 1 && counts.Pending == 3 && counts.Overdue == 1 && !counts.Markdown.Contains("确认季度业务清单") && !counts.IncludesTaskTitles, "默认报告泄露任务标题或指标错误。");
        var report = QqReportDocument.Build(period, tasks, now, true, safe);
        Check(report.Markdown.Contains("完成培训材料") && report.Markdown.Contains("确认季度业务清单") && !report.Markdown.Contains("敏感业务") && !report.Markdown.Contains("secret-body") && !report.Markdown.Contains("https://evil") && !report.Markdown.Contains("@所有人") && !report.Markdown.Contains("不应出现的删除任务"), "报告未按共享规则清理正文/敏感标题/链接/提及。");
        Check(report.IsSafeToShare(safe), "共享报告被自身规则误拦截。");
        var images = await QqReportImageRenderer.RenderAsync(report, CancellationToken.None);
        Check(images.Count > 0 && images.All(x => x.Length < 4_000_000 && x.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})), "图片渲染或上传大小保护错误。");
        await File.WriteAllBytesAsync(Path.Combine(root, "report-page1.png"), images[0]);
        for (var i = 0; i < images.Count; i++) await File.WriteAllBytesAsync(Path.Combine(root, $"report-{i+1}.png"), images[i]);
        var many = QqReportDocument.Build(period, Enumerable.Range(0, 70).Select(i => new LocalTodoTask { Title = $"准备第{i+1}项业务材料并确认办理日期", DueDate = now.Date }).ToList(), now, true, new());
        var pages = await QqReportImageRenderer.RenderAsync(many, CancellationToken.None);
        Check(pages.Count > 1, "长报告未分页。");
        using (var cancel = new CancellationTokenSource())
        { cancel.Cancel(); try { await QqReportImageRenderer.RenderAsync(report, cancel.Token); throw new Exception("图片取消无效。"); } catch (OperationCanceledException) { } }
        using var handler = new RichHandler(); using var http = new HttpClient(handler);
        var settings = new QqNotificationSettings { Enabled = true, AppId = "12345678", AppSecret = "fake-secret", OwnerOpenId = "OWNER1234567890" };
        using var api = new QqBotApi(settings, http);
        await QqReportSender.SendAsync(api, settings.OwnerOpenId, counts, QqReportFormat.Markdown, null, CancellationToken.None, TimeSpan.Zero);
        using (var md = JsonDocument.Parse(handler.Messages.Last()))
            Check(md.RootElement.GetProperty("msg_type").GetInt32() == 2 && md.RootElement.TryGetProperty("markdown", out _) && !md.RootElement.TryGetProperty("content", out _) && !md.RootElement.TryGetProperty("msg_id", out _), "Markdown接口混入文本内容或被动ID。");
        await QqReportSender.SendAsync(api, settings.OwnerOpenId, counts, QqReportFormat.MarkdownFile, "reply-file", CancellationToken.None, TimeSpan.Zero);
        Check(handler.Uploads.Last().Type == 4 && handler.Uploads.Last().Name.EndsWith(".md") && Encoding.UTF8.GetString(handler.Uploads.Last().Data) == counts.Markdown, "Markdown文件类型或UTF8数据错误。");
        using (var file = JsonDocument.Parse(handler.Messages.Last()))
            Check(file.RootElement.GetProperty("msg_type").GetInt32() == 7 && file.RootElement.GetProperty("msg_id").GetString() == "reply-file", "文件消息或回复关联错误。");
        await QqReportSender.SendAsync(api, settings.OwnerOpenId, counts, QqReportFormat.Image, null, CancellationToken.None, TimeSpan.Zero);
        Check(handler.Uploads.Last().Type == 1 && handler.Uploads.Last().Name.EndsWith(".png"), "图片未使用官方本机上传通道。");
        var oversized = new byte[4_000_001]; var before = handler.Requests;
        try { await api.UploadLocalAsync(settings.OwnerOpenId, oversized, true, "test.png", CancellationToken.None); throw new Exception("大文件未阻止。"); } catch (InvalidOperationException) { }
        Check(handler.Requests == before, "大文件阻止前发出请求。");
        var partial = new QqReportDocument { Title = "分段测试", Markdown = string.Join("\n", Enumerable.Range(0, 30).Select(i => "条目" + i + new string('字', 130))) };
        var parts = QqReportDocument.MarkdownParts(partial.Markdown); Check(parts.Count > 1, "Markdown未分段。");
        handler.FailOnMessage = handler.Messages.Count + 2;
        try { await QqReportSender.SendAsync(api, settings.OwnerOpenId, partial, QqReportFormat.Markdown, null, CancellationToken.None, TimeSpan.Zero); throw new Exception("部分失败被忽略。"); }
        catch (QqApiException ex) { Check(!ex.Retryable && ex.Message.Contains("1/"), "部分成功后仍允许整份自动重发。"); }
        handler.FailOnMessage = 0;
        var tooLong = new QqReportDocument { Title = "超长查询", Markdown = string.Join("\n", Enumerable.Range(0, 60).Select(i => "条目" + i + new string('字', 130))) };
        before = handler.Requests;
        try { await QqReportSender.SendAsync(api, settings.OwnerOpenId, tooLong, QqReportFormat.Markdown, "passive-limit", CancellationToken.None, TimeSpan.Zero); throw new Exception("超4条查询未阻止。"); } catch (InvalidOperationException) { }
        Check(handler.Requests == before, "超4条被动回复预检前已外发。");
        await QqReportSender.SendAsync(api, settings.OwnerOpenId, partial, QqReportFormat.Markdown, "passive-parts", CancellationToken.None, TimeSpan.Zero);
        for (var i = 0; i < parts.Count; i++)
        {
            using var part = JsonDocument.Parse(handler.Messages[handler.Messages.Count - parts.Count + i]);
            Check(part.RootElement.GetProperty("msg_seq").GetInt32() == i + 1 && part.RootElement.GetProperty("msg_id").GetString() == "passive-parts", "分段查询序号/关联ID错误。");
        }
        var ledger = new QqNotificationStore(Path.Combine(root, "ledger"));
        var scope = MailSafetyPolicy.Reference(settings.AppId + "|" + settings.OwnerOpenId); settings.PushReports = true; settings.ReportFormat = QqReportFormat.Image;
        await ledger.EnqueueAsync(scope, new("image-period", "report", "报告", counts), CancellationToken.None, false, QqReportFormat.Image);
        Check((await new QqNotificationStore(Path.Combine(root, "ledger")).ReadAsync()).Single().Format == QqReportFormat.Image, "格式未随加密队列持久化。");
        await ledger.ApplyPolicyAsync(settings, new(), CancellationToken.None);
        Check((await ledger.ReadAsync()).Single().State == "Pending", "无标题报告被错误取消。");
        settings.ReportFormat = QqReportFormat.Markdown;
        await ledger.ApplyPolicyAsync(settings, new(), CancellationToken.None);
        Check((await ledger.ReadAsync()).Single().State == "Suppressed" && (await ledger.ReadAsync()).Single().Report is null, "切换格式仍发送旧格式报告。");
        await ledger.EnqueueAsync(scope, new("full-title", "report", "报告", report), CancellationToken.None, true, settings.ReportFormat);
        settings.IncludeTaskTitles = true; settings.IncludeFullReportTaskTitles = false;
        await ledger.ApplyPolicyAsync(settings, new(), CancellationToken.None);
        Check((await ledger.ReadAsync()).All(x => x.State != "Pending"), "旧摘要授权自动扩大为完整报告授权。");
        var config = new SecureSettingsStore(Path.Combine(root, "settings")); await config.SaveAsync(new() { Qq = settings });
        Check((await config.LoadAsync()).Qq.ReportFormat == QqReportFormat.Markdown && !(await config.LoadAsync()).Qq.IncludeFullReportTaskTitles, "格式/独立授权未持久化。");
        var serviceLedger = new QqNotificationStore(Path.Combine(root, "service-ledger"));
        await using (var service = new QqBotService(settings, serviceLedger, api, () => new QqBotTests.FakeSocket()))
        {
            var queries = 0;
            service.ReportQuery = (_, _) => { queries++; return Task.FromResult(counts); };
            await service.StartAsync(CancellationToken.None);
            before = handler.Messages.Count;
            await service.HandleMessageAsync(new("not-owner-report", "OTHER1234567890", "周报", DateTimeOffset.UtcNow), CancellationToken.None);
            Check(queries == 0 && handler.Messages.Count == before, "非本人触发报告查询。");
            var incoming = new QqIncomingMessage("owner-report", settings.OwnerOpenId, "周报", DateTimeOffset.UtcNow);
            await service.HandleMessageAsync(incoming, CancellationToken.None);
            await service.HandleMessageAsync(incoming, CancellationToken.None);
            Check(queries == 1 && handler.Messages.Count == before + 1 && (await serviceLedger.ReadAsync()).Single().State == "Sent", "服务未路由富报告查询或回复去重失效。");
            await service.EnqueueAsync(new("scheduled-report", "report", "本周报告", counts), CancellationToken.None);
            await service.EnqueueAsync(new("scheduled-report", "report", "不重复", counts), CancellationToken.None);
            await service.DispatchAsync(CancellationToken.None);
            Check(handler.Messages.Count == before + 2 && (await serviceLedger.ReadAsync()).All(x => x.State == "Sent" && x.Report is null), "自动报告未路由/重复/发送后仍保留报告正文。");
            settings.Enabled = false;
            before = handler.Messages.Count;
            await service.HandleMessageAsync(new("stopped-query", settings.OwnerOpenId, "月报", DateTimeOffset.UtcNow), CancellationToken.None);
            await service.DispatchAsync(CancellationToken.None);
            Check(handler.Messages.Count == before, "停用后仍查询或发送报告。");
        }
        Console.WriteLine("1.12富报告测试通过：Markdown/PNG/MD文件协议、UTF8、本机直传无公网URL、图表与分页、大小/取消保护、部分成功不整份重发、格式与队列原子保存、切换格式取消、完整标题授权独立、敏感词/链接/提及/正文不外发。未连接真实QQ。");
        Console.WriteLine("报告图片样例：" + Path.Combine(root, "report-page1.png"));
    }
    private sealed class RichHandler : HttpMessageHandler
    {
        public int Requests; public int FailOnMessage;
        public List<string> Messages = [];
        public List<(int Type, string Name, byte[] Data)> Uploads = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++; Check(request.RequestUri!.Host == "api.bot.qq.com", "使用了非官方上传站点。");
            if (request.RequestUri.AbsolutePath.EndsWith("getAppAccessToken")) return Json("{\"access_token\":\"fake-token\",\"expires_in\":7200}");
            if (request.RequestUri.AbsolutePath == "/gateway") return Json("{\"url\":\"wss://api.bot.qq.com/websocket/\"}");
            Check(request.Headers.Authorization?.ToString() == "QQBot fake-token", "富报告接口鉴权错误。");
            var text = await request.Content!.ReadAsStringAsync(ct);
            using var body = JsonDocument.Parse(text); var root = body.RootElement;
            if (request.RequestUri.AbsolutePath.EndsWith("/files"))
            {
                Check(!root.GetProperty("srv_send_msg").GetBoolean() && !root.TryGetProperty("url", out _), "上传阶段直接发送或使用图床URL。");
                Uploads.Add((root.GetProperty("file_type").GetInt32(), root.GetProperty("file_name").GetString()!, Convert.FromBase64String(root.GetProperty("file_data").GetString()!)));
                return Json("{\"file_info\":\"mock-file-info\",\"ttl\":300}");
            }
            Messages.Add(text);
            if (Messages.Count == FailOnMessage) return Json("{\"err_code\":429,\"message\":\"private-error-not-for-log\"}");
            return Json("{\"id\":\"mock-message-id\"}");
        }
        private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };
    }
}
