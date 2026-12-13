using MailDigitalEmployee.App.Services;
using MailDigitalEmployee.App.Models;

var cases = new Dictionary<string, string>
{
    ["×ª·¢: Çë¸üÐÂÏîÄ¿½ø¶È"] = "转发: 请更新项目进度",
    ["ä¸­æ–‡é‚®ä»¶"] = "中文邮件",
    ["正常中文邮件"] = "正常中文邮件",
    ["sender@example.test"] = "sender@example.test",
};

foreach (var (input, expected) in cases)
{
    var actual = ChineseTextRepair.Repair(input);
    if (actual != expected) throw new InvalidOperationException($"乱码修复失败。期望：{expected}；实际：{actual}");
}

Console.WriteLine($"乱码修复测试通过：{cases.Count} 个用例。");
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var legacyEncoding = System.Text.Encoding.GetEncoding("GB18030");
var westernEncoding = System.Text.Encoding.GetEncoding(1252);
var expectedForward = "各位领导，请按时更新相关数据并反馈审批材料。";
var garbledForward = westernEncoding.GetString(legacyEncoding.GetBytes(expectedForward));
var mixedMail = "正常中文签名\n发件人：someone@example.test；转发正文：" + garbledForward + "\n正确的结束语";
var fixedMail = ChineseTextRepair.Repair(mixedMail);
if (fixedMail != mixedMail.Replace(garbledForward, expectedForward)) throw new Exception("同一行中英与乱码混合修复失败：" + fixedMail);
var utf8Garbled = westernEncoding.GetString(System.Text.Encoding.UTF8.GetBytes("中文正文测试"));
if (ChineseTextRepair.Repair("正文：" + utf8Garbled) != "正文：中文正文测试") throw new Exception("UTF8 与 GBK 解码优先级不正确。");
var latinGarbled = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes("邮件反馈"));
if (ChineseTextRepair.Repair(latinGarbled) != "邮件反馈") throw new Exception("Latin1 混淆修复失败。");
foreach (var normal in new[] { "Crème brûlée déjà vu", "Résumé et café", "München", "正常中文与 emoji 😀", "API https://example.test?a=1&b=2" })
    if (ChineseTextRepair.Repair(normal) != normal) throw new Exception("正常内容被误修复：" + normal);
if (ImapMailService.HtmlToText("<p>会议&amp;培训</p><div>时间：9点<br>地点：会议室</div><script>ignore()</script>")
    is not string htmlBody || !htmlBody.Contains("会议&培训") || !htmlBody.Contains("9点\n") || htmlBody.Contains("ignore"))
    throw new Exception("HTML 邮件实体与换行转换失败。");
Console.WriteLine("混合转发正文、UTF8/GB18030/Latin1、正常重音姓名和 HTML 邮件回归通过。");
using (var rawPart = new MimeKit.TextPart("plain"))
using (var mime = new MimeKit.MimeMessage())
{
    rawPart.ContentType.Charset = "utf-8";
    rawPart.Content = new MimeKit.MimeContent(new MemoryStream(legacyEncoding.GetBytes(expectedForward)));
    mime.Body = rawPart;
    if (ImapMailService.ExtractReadableBody(mime) != expectedForward) throw new Exception("错误 MIME 字符集下原始字节恢复失败。");
}

var calendarItems = new List<ActionItem>
{
    new() { SuggestedTitle = "培训", DueDate = new DateTime(2026,10,20), Status = ActionItemStatus.Synced },
    new() { SuggestedTitle = "审批", DueDate = new DateTime(2026,10,20), Status = ActionItemStatus.Completed },
    new() { SuggestedTitle = "已过滤", DueDate = new DateTime(2026,10,20), Status = ActionItemStatus.Filtered },
};
if (WorkCalendarService.TasksOn(calendarItems, new DateTime(2026,10,20)).Count != 2) throw new Exception("按截止日期筛选待办不正确。");
var rangeToday = new DateOnly(2026,10,18);
var rangeEntries = new List<TokenUsageEntry>
{
    new() { StartedAt = DateTimeOffset.Parse("2026-10-11T16:00:00Z"), TotalTokens = 10 },
    new() { StartedAt = DateTimeOffset.Parse("2026-10-11T15:59:59Z"), TotalTokens = 20 },
    new() { StartedAt = DateTimeOffset.Parse("2026-09-18T16:00:00Z"), TotalTokens = 30 },
    new() { StartedAt = DateTimeOffset.Parse("2026-09-18T15:59:59Z"), TotalTokens = 40 },
};
if (TokenAnalyticsService.InRange(rangeEntries, rangeToday, 7).Sum(x => x.TotalTokens) != 10
    || TokenAnalyticsService.InRange(rangeEntries, rangeToday, 30).Sum(x => x.TotalTokens) != 60
    || TokenAnalyticsService.Trend(rangeEntries, rangeToday, 30).Count != 30)
    throw new Exception("7/30天范围或北京时间边界不正确。");
Console.WriteLine("日历和 7/30 天 Token 范围测试通过。");

var defaults = AppSettings.CreateDefault();
if (!defaults.Automation.PollingEnabled || defaults.Automation.PollingIntervalMinutes != 5)
    throw new InvalidOperationException("自动轮询默认设置不正确。");

var statusItem = new ActionItem();
statusItem.Status = ActionItemStatus.Synced;
if (statusItem.StatusText != "已同步") throw new InvalidOperationException("邮件状态显示不正确。");
statusItem.Status = ActionItemStatus.NoAction;
if (statusItem.StatusText != "无需处理") throw new InvalidOperationException("无需处理状态显示不正确。");

Console.WriteLine("自动轮询默认值与收件箱状态测试通过。");

if (!defaults.StartWithWindows || !defaults.TestConnectionsOnStartup || !defaults.Reports.WeeklyEnabled
    || !defaults.Reports.MonthlyEnabled || defaults.Reports.QuarterlyEnabled || defaults.Reports.YearlyEnabled || defaults.Reports.Hour != 17)
    throw new InvalidOperationException("周期总结默认值不正确。");

var workDate = new DateOnly(2026, 10, 14);
var tasks = new List<DailyWorkTask>
{
    new("1", "今天完成培训", true, DateTimeOffset.Parse("2026-10-13T17:00:00Z"), null),
    new("2", "昨天完成任务", true, DateTimeOffset.Parse("2026-10-13T01:00:00Z"), null),
    new("3", "明天完成任务", true, DateTimeOffset.Parse("2026-10-14T17:00:00Z"), null),
    new("4", "今日审批", false, null, DateTimeOffset.Parse("2026-10-14T09:00:00Z")),
    new("5", "逾期反馈", false, null, DateTimeOffset.Parse("2026-10-13T09:00:00Z")),
    new("6", "未定日期的任务", false, null, null),
    new("7", "无完成日期的旧任务", true, null, null),
};
var week = WorkSummaryService.GetPeriod(WorkReportType.Weekly, workDate);
var summary = WorkSummaryService.BuildBody(week, tasks, new DateTime(2026, 10, 14, 17, 0, 0));
if (!summary.Contains("本周期已完成 2 项，当前待完成 3 项") || !summary.Contains("今天完成培训 — 已完成")
    || !summary.Contains("今日审批 — 今日截止") || !summary.Contains("逾期反馈 — 已逾期")
    || !summary.Contains("昨天完成任务") || summary.Contains("明天完成任务") || summary.Contains("无完成日期的旧任务"))
    throw new InvalidOperationException("周期统计、截至时间或待办统计不正确。");
if (week.Start != new DateOnly(2026, 10, 12) || week.End != new DateOnly(2026, 10, 18)
    || week.GenerateFrom != new DateOnly(2026, 10, 16)) throw new Exception("周区间错误。");
var leapMonth = WorkSummaryService.GetPeriod(WorkReportType.Monthly, new DateOnly(2028, 2, 15));
if (leapMonth.End != new DateOnly(2028, 2, 29)) throw new Exception("闰年月末错误。");
var quarter = WorkSummaryService.GetPeriod(WorkReportType.Quarterly, new DateOnly(2026, 5, 9));
if (quarter.Start != new DateOnly(2026, 4, 1) || quarter.End != new DateOnly(2026, 6, 30)) throw new Exception("季度区间错误。");
var year = WorkSummaryService.GetPeriod(WorkReportType.Yearly, workDate);
if (year.Start != new DateOnly(2026, 1, 1) || year.End != new DateOnly(2026, 12, 31)) throw new Exception("年度区间错误。");
var crossYearWeek = WorkSummaryService.GetPeriod(WorkReportType.Weekly, new DateOnly(2027, 1, 1));
if (crossYearWeek.Start != new DateOnly(2026, 12, 28) || crossYearWeek.End != new DateOnly(2027, 1, 3)) throw new Exception("跨年周错误。");

for (var mask = 0; mask < 16; mask++)
{
    var reports = new WorkSummarySettings { WeeklyEnabled = (mask & 1) != 0, MonthlyEnabled = (mask & 2) != 0,
        QuarterlyEnabled = (mask & 4) != 0, YearlyEnabled = (mask & 8) != 0 };
    var selected = WorkSummaryService.GetReports(reports, new DateTime(2026, 10, 14, 9, 0, 0), true);
    if (selected.Count != System.Numerics.BitOperations.PopCount((uint)mask)) throw new Exception("组合开关不独立。");
    foreach (var type in Enum.GetValues<WorkReportType>())
        if (selected.Any(x => x.Type == type) != ((mask & (1 << (int)type)) != 0)) throw new Exception("生成了未选报告。");
}
if (WorkSummaryService.GetReports(defaults.Reports, new DateTime(2026, 10, 16, 16, 59, 0), false).Count != 0
    || WorkSummaryService.GetReports(defaults.Reports, new DateTime(2026, 10, 16, 17, 0, 0), false).Count != 1
    || WorkSummaryService.GetReports(defaults.Reports, new DateTime(2026, 10, 17, 9, 0, 0), false).Count != 1
    || WorkSummaryService.GetReports(defaults.Reports, new DateTime(2026, 10, 19, 18, 0, 0), false).Count != 0)
    throw new Exception("周五定时或周末补生成错误。");
var allReports = new WorkSummarySettings { QuarterlyEnabled = true, YearlyEnabled = true };
var yearEnd = WorkSummaryService.GetReports(allReports, new DateTime(2027, 12, 31, 17, 0, 0), false);
if (yearEnd.Count != 4 || yearEnd.Select(x => x.Key).Distinct().Count() != 4) throw new Exception("年末多周期同时生成错误。");
var monthBody = WorkSummaryService.BuildBody(WorkSummaryService.GetPeriod(WorkReportType.Monthly, workDate),
    new List<DailyWorkTask> { new("8", "上月完成", true, DateTimeOffset.Parse("2026-09-30T10:00:00Z"), null),
        new("9", "本月完成", true, DateTimeOffset.Parse("2026-10-01T10:00:00Z"), null) }, new DateTime(2026, 10, 14, 17, 0, 0));
if (monthBody.Contains("上月完成") || !monthBody.Contains("本月完成")) throw new Exception("周期外记录未排除。");
Console.WriteLine("周期总结通过：16种组合、周/月/季/年边界、闰年、跨年周、17点定时、周末补生成和完成统计。");

var testFolder = Path.Combine(Path.GetTempPath(), "MailDigitalEmployee-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testFolder);
var store = new SecureSettingsStore(testFolder);
defaults.Mail.Username = "demo@example.test";
defaults.Mail.AuthorizationCode = "test-auth-code";
defaults.Model.ApiKey = "test-api-key";
defaults.Model.MaxOutputTokens = 8192; defaults.Model.JsonMode = true; defaults.MinimizeToTray = false;
defaults.Todo.ClientId = Guid.NewGuid().ToString();
defaults.StartWithWindows = false;
defaults.Reports.Hour = 18;
defaults.Reports.WeeklyEnabled = false;
defaults.Reports.QuarterlyEnabled = true;
await store.SaveAsync(defaults);
var raw = await File.ReadAllTextAsync(Path.Combine(testFolder, "settings.json"));
if (raw.Contains("test-auth-code") || raw.Contains("test-api-key")) throw new Exception("凭据未加密。");
var restored = await new SecureSettingsStore(testFolder).LoadAsync();
if (restored.Model.MaxOutputTokens != 8192 || !restored.Model.JsonMode || restored.MinimizeToTray) throw new Exception("输出上限或托盘选项未持久化。");
if (restored.Mail.AuthorizationCode != defaults.Mail.AuthorizationCode || restored.Model.ApiKey != defaults.Model.ApiKey
    || restored.Todo.ClientId != defaults.Todo.ClientId || restored.StartWithWindows || restored.Reports.Hour != 18
    || restored.Reports.WeeklyEnabled || !restored.Reports.MonthlyEnabled || !restored.Reports.QuarterlyEnabled || restored.Reports.YearlyEnabled)
    throw new Exception("重启后配置恢复失败。");
await Task.WhenAll(store.SaveAsync(defaults), store.SaveAsync(defaults));
await new SecureSettingsStore(testFolder).LoadAsync();
Console.WriteLine("加密配置跨实例恢复与并发原子保存测试通过。");

var presetStore=new SecureSettingsStore(Path.Combine(testFolder,"mail-presets"));
foreach(var sample in new[]{
    ("imap.internal.example.test",(MailProviderPreset?)MailProviderPreset.Custom,MailProviderPreset.Custom),
    ("imap.qq.com",(MailProviderPreset?)MailProviderPreset.Custom,MailProviderPreset.Custom),
    ("imap.internal.example.test",(MailProviderPreset?)null,MailProviderPreset.Custom),
    ("IMAP.QQ.COM",(MailProviderPreset?)null,MailProviderPreset.QQ),
    ("imap.exmail.qq.com",(MailProviderPreset?)null,MailProviderPreset.TencentEnterprise)})
{
    var presetSettings=AppSettings.CreateDefault();
    presetSettings.Mail=new(){Host=sample.Item1,Preset=sample.Item2,Port=143,Security=MailSecurityMode.StartTls};
    await presetStore.SaveAsync(presetSettings);
    var recoveredMail=(await new SecureSettingsStore(Path.Combine(testFolder,"mail-presets")).LoadAsync()).Mail;
    if(recoveredMail.ResolvePreset()!=sample.Item3||recoveredMail.Host!=sample.Item1||recoveredMail.Port!=143||recoveredMail.Security!=MailSecurityMode.StartTls)throw new Exception("邮箱类型恢复或旧配置识别改动了连接参数。");
}
Console.WriteLine("1.7.1 邮箱类型配置回归通过：显式自定义保留、旧地址识别、QQ/企业邮、重启持久化且不重写连接参数。");

var legacy = "{\"Mail\":{},\"Model\":{},\"Todo\":{},\"Automation\":{}}";
await File.WriteAllTextAsync(Path.Combine(testFolder, "settings.json"), legacy);
var upgraded = await new SecureSettingsStore(testFolder).LoadAsync();
if (upgraded.Model.MaxOutputTokens != 4096 || upgraded.Model.JsonMode || !upgraded.MinimizeToTray) throw new Exception("旧配置升级默认值错误。");
if (!upgraded.StartWithWindows || !upgraded.TestConnectionsOnStartup || upgraded.Reports.Hour != 17
    || !upgraded.Reports.WeeklyEnabled || !upgraded.Reports.MonthlyEnabled || upgraded.Reports.QuarterlyEnabled || upgraded.Reports.YearlyEnabled)
    throw new Exception("旧配置迁移失败。");
await File.WriteAllTextAsync(Path.Combine(testFolder, "settings.json"), "{\"DailySummary\":{\"Enabled\":true,\"Hour\":18}}");
var migratedDaily = await new SecureSettingsStore(testFolder).LoadAsync();
if (migratedDaily.Reports.Hour != 18 || !migratedDaily.Reports.WeeklyEnabled || !migratedDaily.Reports.MonthlyEnabled
    || migratedDaily.Reports.QuarterlyEnabled || migratedDaily.Reports.YearlyEnabled) throw new Exception("日报配置迁移失败。");
await store.SaveAsync(migratedDaily);
if ((await File.ReadAllTextAsync(Path.Combine(testFolder, "settings.json"))).Contains("DailySummary")) throw new Exception("日报设置未移除。");
Console.WriteLine("旧版本配置兼容测试通过。");

var tokenFolder = Path.Combine(testFolder, "usage-tests");
var usageStore = new TokenUsageStore(tokenFolder);
var tinyBudget = new TokenBudgetSettings { Enabled = true, DailyLimit = 100 };
var concurrent = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
{
    try { return await usageStore.ReserveAsync("并发测试", "mock", 40, 20, tinyBudget, CancellationToken.None, DateTimeOffset.Parse("2026-10-18T15:59:00Z")); }
    catch (TokenBudgetExceededException) { return null; }
}));
if (concurrent.Count(x => x is not null) != 1) throw new Exception("并发预留突破每日额度。");
var firstReservation = concurrent.Single(x => x is not null)!;
await usageStore.CompleteAsync(firstReservation.Id, 10, 5, 15, "成功");
var sameDay = await new TokenUsageStore(tokenFolder).ReadAsync();
if (sameDay.Sum(x => x.TotalTokens) != 15 || sameDay.Any(x => x.Estimated)) throw new Exception("实际 Token 或持久化结算错误。");
await usageStore.ReserveAsync("次日测试", "mock", 40, 20, tinyBudget, CancellationToken.None, DateTimeOffset.Parse("2026-10-18T16:00:00Z"));
if ((await usageStore.ReadAsync()).Select(x => TokenUsageStore.WorkDate(x.StartedAt)).Distinct().Count() != 2)
    throw new Exception("北京时间零点额度重置错误。");

var apiUsage = new TokenUsageStore(Path.Combine(testFolder, "api-usage"));
var handler = new FakeModelHandler();
var http = new System.Net.Http.HttpClient(handler);
var modelSettings = new ModelConnectionSettings { BaseUrl = "https://model.example.test/v1", Model = "fake" };
var budget = new TokenBudgetSettings { Enabled = true, DailyLimit = 100_000 };
var api = new OpenAiCompatibleIntentService(budget, http, apiUsage);
await api.TestConnectionAsync(modelSettings, CancellationToken.None);
if ((await apiUsage.ReadAsync()).Sum(x => x.TotalTokens) != 30 || handler.Calls != 1) throw new Exception("API usage 未入账。");
budget.DailyLimit = 1;
try { await api.TestConnectionAsync(modelSettings, CancellationToken.None); throw new Exception("超额请求未阻止。"); }
catch (TokenBudgetExceededException) { }
if (handler.Calls != 1) throw new Exception("超额仍发出了 HTTP 请求。");
budget.DailyLimit = 100_000;
handler.Content = "{\"choices\":[{\"message\":{\"content\":\"{bad\"}}],\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":10,\"total_tokens\":30}}";
try { await api.AnalyzeAsync(modelSettings, new MailMessageSnapshot { MessageId = "m1", Sender = "fake", Subject = "test", Body = "test", ReceivedAt = DateTimeOffset.Now }, [], CancellationToken.None); throw new Exception("无效 JSON 未拒绝。"); }
catch (InvalidOperationException ex) when (ex.Message.Contains("停止自动重试")) { }
if (handler.Calls != 2 || (await apiUsage.ReadAsync()).Sum(x => x.TotalTokens) != 60) throw new Exception("无效 JSON 触发了额外修复调用或未记录费用。");
handler.Content = "{}";
await api.TestConnectionAsync(modelSettings, CancellationToken.None);
if (!(await apiUsage.ReadAsync()).Last().Estimated) throw new Exception("缺少 usage 未采用保守估算。");
handler.Code = System.Net.HttpStatusCode.TooManyRequests;
try { await api.TestConnectionAsync(modelSettings, CancellationToken.None); throw new Exception("429 未报告。"); }
catch (System.Net.Http.HttpRequestException) { }
if (!(await apiUsage.ReadAsync()).Last().Status.Contains("429")) throw new Exception("失败调用未记录。");
handler.Code = System.Net.HttpStatusCode.OK;
handler.Content = System.Text.Json.JsonSerializer.Serialize(new
{
    choices = new[] { new { message = new { content = "{\"isActionable\":true,\"summary\":\"参加培训\",\"confidence\":90,\"taskTitle\":\"参加培训\"}" } } },
    usage = new { prompt_tokens = 20, completion_tokens = 10, total_tokens = 30 },
});
var validIntent = await api.AnalyzeAsync(modelSettings, new MailMessageSnapshot { MessageId = "valid", Sender = "fake", Subject = "test", Body = "test" }, [], CancellationToken.None);
if (!validIntent.IsActionable || validIntent.TaskTitle != "参加培训") throw new Exception("正常分析结果解析回归。");

var cacheFolder = Path.Combine(testFolder, "analysis-cache");
var cache = new AnalysisCacheStore(cacheFolder);
await cache.PutAsync("failed-message", null, true);
if ((await new AnalysisCacheStore(cacheFolder).GetAsync("failed-message"))?.Failed != true) throw new Exception("重启丢失停止重试状态。");
if (await cache.AllowFailedRetryAsync() != 1 || await cache.GetAsync("failed-message") is not null) throw new Exception("主动重试未释放失败记录。");
await cache.PutAsync("ok-message", new IntentResult { Summary = "cached", IsActionable = true }, false);
if ((await new AnalysisCacheStore(cacheFolder).GetAsync("ok-message"))?.Result?.Summary != "cached") throw new Exception("成功分析未即时缓存。");
Console.WriteLine("Token 测试通过：并发上限、北京时间换日、重启保留、API usage 入账、超额零请求、失败无自动修复、缺失用量估算、失败暂停及成功缓存。");

if (new ModelConnectionSettings().MaxOutputTokens != 4096 || !new AppSettings().MinimizeToTray) throw new Exception("新默认值不正确。");
var configurableSettings = new ModelConnectionSettings { BaseUrl = "https://example.test/v1", Model = "mock", MaxOutputTokens = 8192, JsonMode = true };
handler.Content = System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "length", message = new { content = "{partial" } } }, usage = new { prompt_tokens = 20, completion_tokens = 8192, total_tokens = 8212, completion_tokens_details = new { reasoning_tokens = 8000 } } });
var callBefore = handler.Calls;
var privateMail = new MailMessageSnapshot { MessageId = "secret-mail@example.test", Sender = "private-sender@example.test", Subject = "private-subject", Body = "private-body" };
try { await api.AnalyzeAsync(configurableSettings, privateMail, [], CancellationToken.None); throw new Exception("截断未拒绝。"); }
catch (InvalidOperationException ex) when (ex.Message.Contains("截断")) { }
var clipped = (await apiUsage.ReadAsync()).Last();
if (handler.Calls != callBefore + 1 || clipped.FinishReason != "length" || clipped.FailureCode != "output_limit" || clipped.OutputLimit != 8192 || clipped.ReasoningTokens != 8000 || clipped.MailReference.Length != 16 || clipped.Estimated) throw new Exception("截断诊断或单次请求保护失败。");
using (var request = System.Text.Json.JsonDocument.Parse(handler.LastPayload))
    if (request.RootElement.GetProperty("max_tokens").GetInt32() != 8192 || request.RootElement.GetProperty("response_format").GetProperty("type").GetString() != "json_object") throw new Exception("可配置输出参数未发送。");
var diagnostic = DiagnosticsExporter.Serialize(await apiUsage.ReadAsync());
if (diagnostic.Contains("private-body") || diagnostic.Contains("private-subject") || diagnostic.Contains("secret-mail@") || diagnostic.Contains("private-sender@")) throw new Exception("诊断泄露邮件数据。");
configurableSettings.MaxOutputTokens = 0;
callBefore = handler.Calls;
try { await api.AnalyzeAsync(configurableSettings,privateMail,[],CancellationToken.None); throw new Exception("错误上限未拦截。"); }
catch (InvalidOperationException ex) when (ex.Message.Contains("256")) { }
if (handler.Calls != callBefore) throw new Exception("错误上限仍调用接口。");
configurableSettings.MaxOutputTokens = 4096; configurableSettings.JsonMode = false;
handler.Content = System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = "{\"isActionable\":false,\"summary\":\"测试\",\"confidence\":90}" } } }, usage = new { prompt_tokens=20, completion_tokens=10, total_tokens=30 } });
configurableSettings.MaxOutputTokens = ModelConnectionSettings.MaximumOutputTokens;
callBefore = handler.Calls;
try { await api.AnalyzeAsync(configurableSettings,privateMail,[],CancellationToken.None); throw new Exception("384K未预先执行额度保护。"); }
catch (TokenBudgetExceededException) { }
if(handler.Calls!=callBefore)throw new Exception("大输出额度不足仍发送请求。");
budget.Enabled=false;
await api.AnalyzeAsync(configurableSettings,privateMail,[],CancellationToken.None);
using(var request=System.Text.Json.JsonDocument.Parse(handler.LastPayload))
    if(request.RootElement.GetProperty("max_tokens").GetInt32()!=393216)throw new Exception("384K参数未原样发送。");
configurableSettings.MaxOutputTokens=393217;callBefore=handler.Calls;
try { await api.AnalyzeAsync(configurableSettings,privateMail,[],CancellationToken.None); throw new Exception("超出软件上限未阻止。"); }
catch (InvalidOperationException ex) when (ex.Message.Contains("393216")) { }
if(handler.Calls!=callBefore)throw new Exception("超出软件上限仍发送请求。");
configurableSettings.MaxOutputTokens=4096;budget.Enabled=true;
Console.WriteLine("1.7 输出回归通过：384K原样发送、超上限零请求、大输出仍受每日额度保护，默认不变。");
foreach (var errorCase in new[] { ("stop", "", "empty_content"), ("content_filter", "refused", "content_filter"), ("stop", "{bad", "invalid_json_or_fields") })
{
    handler.Content = System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = errorCase.Item1, message = new { content = errorCase.Item2 } } }, usage = new { prompt_tokens=20, completion_tokens=10, total_tokens=30 } });
    callBefore = handler.Calls;
    try { await api.AnalyzeAsync(configurableSettings,privateMail,[],CancellationToken.None); throw new Exception("无效内容未拒绝。"); }
    catch (InvalidOperationException ex) when (ex.Message.Contains("停止自动重试")) { }
    if ((await apiUsage.ReadAsync()).Last().FailureCode != errorCase.Item3 || handler.Calls != callBefore+1) throw new Exception("失败类型或不重试保护错误。");
}
var filterItems = new[] { new ActionItem { MessageId="f1", Status=ActionItemStatus.NeedsReview }, new ActionItem { MessageId="f2",Status=ActionItemStatus.Completed }, new ActionItem {MessageId="f3",Status=ActionItemStatus.Filtered} };
if (WorkCalendarService.FilterTasks(filterItems,"review",DateTime.Today).Count != 1 || WorkCalendarService.FilterTasks(filterItems,"all",DateTime.Today).Count != 2) throw new Exception("工作数字筛选失败。");
Console.WriteLine("1.5 回归通过：可配置输出/JSON模式、截断/空正文/内容策略/无效JSON分类、推理用量、脱敏导出、不自动重试和工作筛选。");
await LocalTodoTests.RunAsync();
await BudgetRefreshTests.RunAsync();
await MarkdownReportTests.RunAsync();
await NextVersionTests.RunAsync();
await QqBotTests.RunAsync();
await QqRichReportTests.RunAsync();
await QuantumImTests.RunAsync();
await ChatTaskTests.RunAsync();
ChatTodoQueryTests.Run();
await WeChatTests.RunAsync();
await BotConnectionTests.RunAsync();

sealed class FakeModelHandler : System.Net.Http.HttpMessageHandler
{
    public string LastPayload { get; private set; } = "";
    public int Calls { get; private set; }
    public string Content { get; set; } = "{\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":10,\"total_tokens\":30}}";
    public System.Net.HttpStatusCode Code { get; set; } = System.Net.HttpStatusCode.OK;
    protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        LastPayload = await request.Content!.ReadAsStringAsync(ct);
        return new System.Net.Http.HttpResponseMessage(Code) { Content = new System.Net.Http.StringContent(Content) };
    }
}
