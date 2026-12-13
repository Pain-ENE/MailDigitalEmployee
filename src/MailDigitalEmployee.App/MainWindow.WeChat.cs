using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using MailDigitalEmployee.App.Services;
using QRCoder;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private readonly WeChatConnectionStore _weChatStore = new();
    private readonly WeChatGateway _weChat = new();
    private readonly SemaphoreSlim _weChatWrites = new(1, 1);
    private WeChatConnection? _weChatConnection;
    private CancellationTokenSource? _weChatBinding, _weChatSession;
    private string _weChatPin = "";
    private bool _weChatBusy, _weChatOnline, _weChatRestoring, _weChatCancelRequested;

    private void InitializeWeChatExperience() => Closed += (_, _) =>
    {
        _weChatBinding?.Cancel();
        StopWeChat();
    };

    private async Task RestoreWeChatAsync()
    {
        if (_diagnosticMode) return;
        _weChatRestoring = true;
        UpdateWeChatButtons();
        try
        {
            _weChatConnection = await _weChatStore.ReadAsync(_lifetimeCts.Token);
            StartWeChat();
        }
        catch (OperationCanceledException) { }
        catch { WeChatStatusText.Text = "微信凭据无法读取。请重新扫码绑定。"; }
        finally { _weChatRestoring = false; UpdateWeChatButtons(); }
    }

    private bool _weChatOptionsFailed;
    private string WeChatReportReadiness() => _weChatConnection switch
    {
        _ when _weChatRestoring => "正在读取微信配置…",
        _ when _weChatBusy => "正在更新微信设置…",
        _ when _weChatOptionsFailed => "更改未保存，请重试",
        null => "未绑定 · 请先扫码",
        { WeeklyReports: false } => "未开启周报推送",
        { Enabled: false } => "通道已暂停 · 请恢复连接",
        _ when !_weChatOnline => "微信未连接 · 请检查通道",
        { Context.Length: 0 } => "已连接 · 请在微信向机器人发送「帮助」",
        _ => "已就绪 · 仅发送统计摘要"
    };

    private void UpdateWeChatButtons()
    {
        var connection = _weChatConnection;
        var busy = _weChatBusy || _weChatRestoring || _weChatBinding is not null;
        WeChatBindButton.IsEnabled = !_weChatBusy && !_weChatRestoring;
        WeChatBindButton.Content = _weChatBinding is not null ? "取消扫码" : connection is null ? "扫码绑定" : "重新扫码";
        WeChatToggleButton.Visibility = WeChatUnbindButton.Visibility = WeChatTestButton.Visibility = connection is not null ? Visibility.Visible : Visibility.Collapsed;
        WeChatToggleButton.Content = connection?.Enabled == true ? "暂停通道" : "恢复通道";
        WeChatToggleButton.IsEnabled = WeChatUnbindButton.IsEnabled = !busy;
        WeChatTestButton.IsEnabled = !busy && _weChatOnline && connection is { Context.Length: > 0 };
        WeChatChatTasksBox.IsEnabled = WeChatWeeklyBox.IsEnabled = !busy && connection is not null;
        WeChatChatTasksBox.IsChecked = connection?.ChatTasks == true;
        WeChatWeeklyBox.IsChecked = connection?.WeeklyReports == true;
        WeeklyWeChatBox.IsEnabled = WeChatWeeklyBox.IsEnabled;
        WeeklyWeChatBox.IsChecked = WeChatWeeklyBox.IsChecked;
        WeChatDeliveryStatus.Text = WeChatReportReadiness();
    }

    private async void WeChatBind_Click(object sender, RoutedEventArgs e)
    {
        if (_weChatBinding is not null) { _weChatCancelRequested = true; _weChatBinding.Cancel(); return; }
        if (_diagnosticMode || _weChatBusy || _weChatRestoring) return;
        using var binding = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        binding.CancelAfter(TimeSpan.FromMinutes(4));
        _weChatBinding = binding;
        _weChatCancelRequested = false;
        var ct = binding.Token;
        StopWeChat();
        WeChatStatusText.Text = "正在获取微信绑定二维码…";
        UpdateWeChatButtons();
        string? error = null;
        var phase = "获取绑定二维码";
        try
        {
            var previous = _weChatConnection;
            var qr = await _weChat.StartBindingAsync(previous?.Account.Token ?? "", ct);
            phase = "显示绑定二维码";
            using (var data = QRCodeGenerator.GenerateQrCode(qr.Content, QRCodeGenerator.ECCLevel.M))
            using (var png = new PngByteQRCode(data))
            using (var stream = new MemoryStream(png.GetGraphic(7)))
            {
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit();
                image.Freeze();
                WeChatQrImage.Source = image;
            }
            WeChatQrImage.Visibility = Visibility.Visible;
            WeChatStatusText.Text = "请用本人微信扫码并在手机上确认。";
            phase = "等待微信确认";
            var origin = "https://ilinkai.weixin.qq.com";
            var pollFailures = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var pin = _weChatPin;
                _weChatPin = "";
                WeChatBinding result;
                try { result = await _weChat.PollBindingAsync(origin, qr.Ticket, pin, ct); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
                catch (HttpRequestException ex) when (IsTransientWeChatPollFailure(ex) && ++pollFailures <= 2)
                {
                    WeChatStatusText.Text = "微信确认请求暂时中断，正在重连。请保留当前二维码。";
                    await Task.Delay(TimeSpan.FromSeconds(pollFailures * 2), ct);
                    continue;
                }
                pollFailures = 0;
                if (result.Status == "wait" && WeChatPinPanel.Visibility != Visibility.Visible)
                    WeChatStatusText.Text = "等待本人微信扫码或在手机上确认。";
                if (result.Account is { } account)
                {
                    var same = previous?.Account.BotId == account.BotId && previous.Account.OwnerId == account.OwnerId;
                    var next = same ? previous! with { Account = account, Enabled = true } : new WeChatConnection(account, DateTimeOffset.UtcNow);
                    phase = "保存微信绑定";
                    await EditWeChatAsync(_ => next, ct);
                    _lastSummaryCheck = DateTime.MinValue;
                    break;
                }
                if (result.Status is "expired" or "verify_code_blocked") throw new InvalidOperationException("二维码已失效，请重新扫码绑定。");
                if (result.Status == "binded_redirect") throw new InvalidOperationException("微信未签发新凭据。若当前连接已失效，请在微信端解除旧机器人绑定后重试。");
                if (result.Status == "scaned_but_redirect" && result.RedirectHost.Length > 0)
                    origin = WeChatGateway.TrustedOrigin("https://" + result.RedirectHost);
                if (result.Status.Contains("need_verifycode", StringComparison.Ordinal))
                {
                    WeChatPinPanel.Visibility = Visibility.Visible;
                    WeChatStatusText.Text = "请输入微信手机端显示的验证码。";
                    while (_weChatPin.Length == 0) await Task.Delay(250, ct);
                }
                else if (result.Status == "scaned")
                {
                    WeChatPinPanel.Visibility = Visibility.Collapsed;
                    WeChatStatusText.Text = "已扫码，请在手机上确认绑定。";
                }
                await Task.Delay(800, ct);
            }
        }
        catch (OperationCanceledException) { error = _weChatCancelRequested ? "已取消微信扫码。" : phase + "超时，请重新扫码。"; }
        catch (HttpRequestException ex) { error = $"{phase}失败。{DescribeWeChatRequestFailure(ex)}"; }
        catch (JsonException) { error = $"{phase}失败。微信接口返回了无法识别的数据。"; }
        catch (Exception ex) when (phase == "保存微信绑定" && ex is IOException or UnauthorizedAccessException or CryptographicException)
        { error = "微信已确认，本机保存绑定失败。请检查当前 Windows 用户的数据目录权限。"; }
        catch (InvalidOperationException ex) when (phase != "显示绑定二维码") { error = ex.Message; }
        catch { error = $"{phase}失败，请重新扫码。"; }
        finally
        {
            _weChatBinding = null;
            _weChatPin = "";
            WeChatPinBox.Clear();
            WeChatPinPanel.Visibility = WeChatQrImage.Visibility = Visibility.Collapsed;
            WeChatQrImage.Source = null;
            if (!_lifetimeCts.IsCancellationRequested) StartWeChat(error);
        }
    }

    private static bool IsTransientWeChatPollFailure(HttpRequestException error) =>
        error.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
        || error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded;

    private static string DescribeWeChatRequestFailure(HttpRequestException error)
    {
        if (error.StatusCode is { } status)
            return $"微信接口返回 HTTP {(int)status}，请稍后重试。";
        return error.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "当前电脑无法解析微信服务地址，请检查 DNS。",
            HttpRequestError.SecureConnectionError => "连接微信时证书校验或 TLS 握手失败，请检查系统时间和代理设置。",
            HttpRequestError.ProxyTunnelError => "当前网络代理无法连接微信服务，请检查代理设置。",
            _ => "当前电脑无法连接微信服务，请检查网络后重试。"
        };
    }

    private void WeChatPin_Click(object sender, RoutedEventArgs e)
    {
        var pin = WeChatPinBox.Text.Trim();
        if (pin.Length > 0 && pin.All(char.IsAsciiDigit)) { _weChatPin = pin; WeChatPinBox.Clear(); }
        else WeChatStatusText.Text = "请输入微信显示的数字验证码。";
    }

    private async void WeChatToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_weChatConnection is not { } current) return;
        await RunWeChatActionAsync(async ct =>
        {
            if (current.Enabled) StopWeChat();
            await EditWeChatAsync(x => x is null ? null : x with { Enabled = !current.Enabled }, ct);
            StartWeChat();
        });
    }

    private async void WeChatUnbind_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "清除本机微信凭据？需要再次扫码才能恢复。", "清除微信绑定", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await RunWeChatActionAsync(async ct =>
        {
            StopWeChat();
            await EditWeChatAsync(_ => null, ct);
            WeChatStatusText.Text = "未绑定";
        });
    }

    private async void WeChatOptions_Click(object sender, RoutedEventArgs e)
    {
        var tasks = WeChatChatTasksBox.IsChecked == true;
        var weekly = (sender == WeeklyWeChatBox ? WeeklyWeChatBox : WeChatWeeklyBox).IsChecked == true;
        await RunWeChatActionAsync(async ct =>
        {
            _weChatOptionsFailed = true;
            await EditWeChatAsync(x => x is null ? null : x with { ChatTasks = tasks, WeeklyReports = weekly }, ct);
            _weChatOptionsFailed = false;
            if (weekly) _lastSummaryCheck = DateTime.MinValue;
        });
    }

    private async void WeChatTest_Click(object sender, RoutedEventArgs e) => await RunWeChatActionAsync(async ct =>
    {
        if (_weChatConnection is not { Enabled: true, Context.Length: > 0 } current || !_weChatOnline) return;
        await SendTrackedWeChatAsync(current.Account, current.Context, "邮箱助手微信通道测试。", Guid.NewGuid().ToString("N"), "test", ct);
        WeChatStatusText.Text = "平台已接收测试消息，请在本人微信确认。";
    });

    private async Task RunWeChatActionAsync(Func<CancellationToken, Task> action)
    {
        if (_weChatBusy || _weChatBinding is not null) return;
        _weChatBusy = true;
        _weChatOptionsFailed = false;
        UpdateWeChatButtons();
        try { await action(_lifetimeCts.Token); }
        catch (WeChatSessionExpiredException ex) { StopWeChat(); WeChatStatusText.Text = ex.Message; }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested) { }
        catch { WeChatStatusText.Text = "微信操作未完成，请检查连接状态后重试。"; }
        finally { _weChatBusy = false; UpdateWeChatButtons(); }
    }

    private async Task<bool> EditWeChatAsync(Func<WeChatConnection?, WeChatConnection?> edit, CancellationToken ct)
    {
        await _weChatWrites.WaitAsync(ct);
        try
        {
            var next = edit(_weChatConnection);
            if (ReferenceEquals(next, _weChatConnection)) return false;
            await _weChatStore.SaveAsync(next, ct);
            _weChatConnection = next;
            return true;
        }
        finally { _weChatWrites.Release(); }
    }

    private void StopWeChat()
    {
        var session = _weChatSession;
        _weChatSession = null;
        session?.Cancel();
        _weChatOnline = false;
    }

    private void StartWeChat(string? notice = null)
    {
        StopWeChat();
        if (_weChatConnection is not { Enabled: true } current)
        {
            WeChatStatusText.Text = notice ?? (_weChatConnection is null ? "未绑定" : "已暂停");
            UpdateWeChatButtons();
            return;
        }
        var session = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _weChatSession = session;
        WeChatStatusText.Text = notice is null ? "已绑定，正在连接…" : notice + " 正在恢复原连接…";
        UpdateWeChatButtons();
        _ = ReceiveWeChatAsync(current.Account, session);
    }

    private async Task ReceiveWeChatAsync(WeChatAccount account, CancellationTokenSource session)
    {
        var ct = session.Token;
        var delay = 2;
        try
        {
            while (!ct.IsCancellationRequested && _weChatConnection is { Enabled: true } current && ReferenceEquals(current.Account, account))
            {
                try
                {
                    if (!_weChatOnline)
                    {
                        try { await _weChat.NotifyAsync(account, ct); }
                        catch (HttpRequestException) when (!ct.IsCancellationRequested) { }
                    }
                    var updates = await _weChat.ReceiveAsync(account, current.Cursor, ct);
                    ct.ThrowIfCancellationRequested();
                    var first = !_weChatOnline;
                    _weChatOnline = true;
                    if (first) { WeChatStatusText.Text = current.Context.Length == 0 ? "已连接。请用本人微信向机器人发送「帮助」。" : "已连接"; UpdateWeChatButtons(); }
                    delay = 2;
                    foreach (var message in updates.Messages)
                    {
                        if (message.Time < current.BoundAt.AddMinutes(-1)) continue;
                        await HandleWeChatMessageAsync(account, message, ct);
                    }
                    if (updates.Cursor.Length > 0 && updates.Cursor.Length <= 512_000)
                        await EditWeChatAsync(x => x is { Enabled: true } && ReferenceEquals(x.Account, account) && x.Cursor != updates.Cursor
                            ? x with { Cursor = updates.Cursor } : x, ct);
                    if (updates.Messages.Count == 0) await Task.Delay(450, ct);
                }
                catch (WeChatSessionExpiredException ex) { if (!ct.IsCancellationRequested) WeChatStatusText.Text = ex.Message; break; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch
                {
                    _weChatOnline = false;
                    if (ct.IsCancellationRequested) break;
                    WeChatStatusText.Text = "微信连接暂不可用，正在重连。";
                    UpdateWeChatButtons();
                    await Task.Delay(TimeSpan.FromSeconds(delay), ct);
                    delay = Math.Min(delay * 2, 60);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_weChatSession, session)) { _weChatSession = null; _weChatOnline = false; UpdateWeChatButtons(); }
            session.Dispose();
        }
    }

    private async Task HandleWeChatMessageAsync(WeChatAccount account, WeChatMessage message, CancellationToken ct)
    {
        var key = MailSafetyPolicy.Reference(account.BotId + "|" + account.OwnerId + "|" + message.Id);
        var needsFirstContext = _weChatConnection is { WeeklyReports: true, Context.Length: 0 };
        var newMessage = await EditWeChatAsync(x => x is { Enabled: true } && ReferenceEquals(x.Account, account) && !x.Received.Contains(key)
            ? x with { Context = message.Context, Received = x.Received.TakeLast(255).Append(key).ToArray() } : x, ct);
        if (!newMessage) return;
        if (needsFirstContext) _lastSummaryCheck = DateTime.MinValue;
        UpdateWeChatButtons();
        var command = ChatTaskInbox.ReadFixedCommand(message.Text);
        var useAi = command is null && _settings.Model.IsEnabled();
        var todoQuery = command is null && !useAi ? ChatTodoQuery.Read(message.Text, message.Time) : null;
        var response = todoQuery is not null ? await QueryChatTodoAsync(todoQuery, ct) : command switch
        {
            "帮助" => "邮箱助手已连接。可发送「待办」「周报」「月报」「告警」。" + ChatTodoQuery.Help + "启用私聊转待办后，也可以直接发送要做的事。",
            "告警" => $"安全记录 {(await _securityAudit.ReadAsync(ct)).Count} 条，请在邮箱助手核查。",
            "待办" => QqSummaryBuilder.Tasks(await _todoStore.ReadAsync(), false, _settings.Safety),
            "周报" or "月报" => await BuildWeChatReportAsync(command, WorkSummaryService.Now),
            _ when useAi || _weChatConnection?.ChatTasks == true => await HandleChatTaskAsync("wechat", key, message.Text, message.Time,
                () => _weChatConnection is { Enabled: true } state && ReferenceEquals(state.Account, account), () => _weChatConnection?.ChatTasks == true, ct),
            _ => "私聊转待办未开启。请在邮箱助手的微信机器人设置中启用，或发送「帮助」。"
        };
        ct.ThrowIfCancellationRequested();
        await SendTrackedWeChatAsync(account, message.Context, response, key, command is null ? "聊天待办回复" : "查询回复", ct);
    }

    private async Task<string> BuildWeChatReportAsync(string command, DateTime now) => QqSummaryBuilder.Report(
        WorkSummaryService.GetPeriod(command == "周报" ? WorkReportType.Weekly : WorkReportType.Monthly, DateOnly.FromDateTime(now)),
        await _todoStore.ReadAsync(), now, false, _settings.Safety);

    private async Task SendWeChatWeeklyReportsAsync(IReadOnlyList<WorkReportPeriod> periods, DateTime now, CancellationToken ct)
    {
        if (!_weChatOnline || _weChatSession is not { } session || _weChatConnection is not { Enabled: true, WeeklyReports: true, Context.Length: > 0 } connection) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Token);
        var token = linked.Token;
        var account = connection.Account;
        try
        {
            foreach (var period in periods.Where(x => x.Type == WorkReportType.Weekly))
            {
                if (connection.WeeklyAttempts.Contains(period.Key)) continue;
                var report = QqSummaryBuilder.Report(period, await _todoStore.ReadAsync(), now, false, _settings.Safety);
                var reserved = await EditWeChatAsync(x => x is { Enabled: true, WeeklyReports: true } && ReferenceEquals(x.Account, account) && !x.WeeklyAttempts.Contains(period.Key)
                    ? x with { WeeklyAttempts = x.WeeklyAttempts.TakeLast(104).Append(period.Key).ToArray() } : x, token);
                if (!reserved || _weChatConnection is not { Enabled: true, WeeklyReports: true } target || !ReferenceEquals(target.Account, account)) continue;
                await SendTrackedWeChatAsync(account, target.Context, report, MailSafetyPolicy.Reference(period.Key + "|" + account.BotId), "report", token);
                WeChatStatusText.Text = "周报摘要已交给微信，请在本人微信查看。";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (WeChatSessionExpiredException ex) { StopWeChat(); WeChatStatusText.Text = ex.Message; UpdateWeChatButtons(); }
        catch { WeChatStatusText.Text = "微信周报送达待确认。请在微信检查，应用不会自动重复发送。"; }
    }

    private async Task SendTrackedWeChatAsync(WeChatAccount account, string context, string content, string key, string kind, CancellationToken ct)
    {
        var state = "Uncertain";
        try { await _weChat.SendAsync(account, context, content, key, ct); state = "Sent"; }
        finally
        {
            if (!_lifetimeCts.IsCancellationRequested)
            {
                try
                {
                    await _weChatRecordStore.MutateAsync(rows =>
                    {
                        rows.Add(new() { Key = key, Kind = kind, State = state, Detail = "", Attempts = 1 });
                        if (rows.Count > 500) rows.RemoveRange(0, rows.Count - 500);
                    }, _lifetimeCts.Token);
                }
                catch (OperationCanceledException) { }
                catch { StatusBarText.Text = "微信通知记录暂时无法保存。"; }
            }
        }
    }
}
