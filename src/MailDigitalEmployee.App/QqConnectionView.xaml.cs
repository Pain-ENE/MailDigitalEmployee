using System.Windows;
using System.Windows.Controls;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class QqConnectionView : UserControl
{
    private QqNotificationSettings _saved = new();
    private bool _loading;
    private bool _connected;
    private bool _busy;
    private bool _connecting;
    public event EventHandler<string>? ActionRequested;
    public QqConnectionView()
    {
        InitializeComponent(); SetState(false, "尚未连接");
        EnableBox.Checked += DraftChanged; EnableBox.Unchecked += DraftChanged;
        foreach (var box in new[] { ReportsBox, SecurityBox, TitlesBox, FullTitlesBox, ChatTasksBox }) { box.Checked += DraftChanged; box.Unchecked += DraftChanged; }
        AppIdBox.TextChanged += (_, _) => DraftChanged(this, new RoutedEventArgs());
        SecretBox.PasswordChanged += DraftChanged;
        ReportFormatBox.SelectionChanged += (_, _) => { UpdateFormatHint(); DraftChanged(this, new RoutedEventArgs()); };
        UpdateFormatHint();
    }
    public void Configure(QqNotificationSettings settings)
    {
        _loading = true;
        _saved = settings; EnableBox.IsChecked = settings.Enabled; AppIdBox.Text = settings.AppId; SecretBox.Password = settings.AppSecret;
        ReportsBox.IsChecked = settings.PushReports; SecurityBox.IsChecked = settings.PushSecurityAlerts; TitlesBox.IsChecked = settings.IncludeTaskTitles;
        FullTitlesBox.IsChecked = settings.IncludeFullReportTaskTitles;
        ChatTasksBox.IsChecked = settings.AllowChatTasks;
        ReportFormatBox.SelectedIndex = settings.ReportFormat switch { QqReportFormat.Image => 1, QqReportFormat.MarkdownFile => 2, _ => 0 };
        OwnerText.Text = settings.OwnerOpenId.Length > 0 ? "已绑定本人 QQ · 标识 …" + settings.OwnerOpenId[^Math.Min(6, settings.OwnerOpenId.Length)..] : "未绑定 · 不会发送工作数据";
        BindButton.IsEnabled = settings.OwnerOpenId.Length == 0; UnbindButton.IsEnabled = settings.OwnerOpenId.Length > 0;
        BindingPanel.Visibility = Visibility.Collapsed; BindingCodeText.Clear();
        _loading = false; UpdateFormatHint(); UpdateBadge();
    }
    public QqNotificationSettings ReadSettings(bool validate = true)
    {
        var appId = AppIdBox.Text.Trim(); var secret = SecretBox.Password.Trim();
        var settings = new QqNotificationSettings { Enabled = EnableBox.IsChecked == true, AppId = appId, AppSecret = secret,
            OwnerOpenId = appId == _saved.AppId && secret == _saved.AppSecret ? _saved.OwnerOpenId : "",
            PushReports = ReportsBox.IsChecked == true, PushSecurityAlerts = SecurityBox.IsChecked == true, IncludeTaskTitles = TitlesBox.IsChecked == true,
            IncludeFullReportTaskTitles = FullTitlesBox.IsChecked == true, AllowChatTasks = ChatTasksBox.IsChecked == true, ReportFormat = SelectedFormat };
        if (validate && settings.Enabled) QqBotApi.Validate(settings);
        return settings;
    }
    public QqNotificationSettings ReadForGeneralSave(out string warning)
    {
        var settings = ReadSettings(validate: false);
        warning = "";
        if (!settings.Enabled) return settings;
        try { QqBotApi.Validate(settings); }
        catch (InvalidOperationException ex)
        {
            settings.Enabled = false;
            warning = "QQ 已保存为停用草稿。" + ex.Message;
        }
        return settings;
    }
    public void SetState(bool connected, string status)
    {
        _connected = connected; _connecting = status.StartsWith("正在连接 QQ", StringComparison.Ordinal);
        StatusText.Text = status; UpdateBadge(); TestButton.IsEnabled = connected && _saved.OwnerOpenId.Length > 0;
    }
    public void RefreshButtons(bool connected)
    {
        BindButton.IsEnabled = connected && _saved.OwnerOpenId.Length == 0;
        TestButton.IsEnabled = connected && _saved.OwnerOpenId.Length > 0;
        UnbindButton.IsEnabled = _saved.OwnerOpenId.Length > 0;
        FormatTestButton.IsEnabled = connected && _saved.OwnerOpenId.Length > 0;
    }
    public void SetBusy(bool busy)
    {
        _busy = busy;
        EnableBox.IsEnabled = AppIdBox.IsEnabled = SecretBox.IsEnabled = ReportsBox.IsEnabled = SecurityBox.IsEnabled = TitlesBox.IsEnabled = FullTitlesBox.IsEnabled = ChatTasksBox.IsEnabled = ReportFormatBox.IsEnabled = !busy;
        FormatTestButton.IsEnabled = !busy && _connected && _saved.OwnerOpenId.Length > 0;
        ConnectButton.IsEnabled = StopButton.IsEnabled = BindButton.IsEnabled = UnbindButton.IsEnabled = TestButton.IsEnabled = !busy;
        ConnectButton.Content = busy ? "正在处理…" : "保存并连接";
        UpdateBadge();
    }
    public void ShowBindingCode(string code)
    {
        BindingCodeText.Text = "绑定 " + code; BindingPanel.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => BindingPanel.BringIntoView());
    }
    public void ShowTestFeedback(string message) => TestFeedback.Text = message;
    public void ShowFormatFeedback(string message) => FormatFeedback.Text = message;
    private QqReportFormat SelectedFormat => ReportFormatBox.SelectedIndex switch { 1 => QqReportFormat.Image, 2 => QqReportFormat.MarkdownFile, _ => QqReportFormat.Markdown };
    public bool HasDraft => !_loading && (EnableBox.IsChecked == true != _saved.Enabled || AppIdBox.Text.Trim() != _saved.AppId || SecretBox.Password.Trim() != _saved.AppSecret
        || ReportsBox.IsChecked == true != _saved.PushReports || SecurityBox.IsChecked == true != _saved.PushSecurityAlerts
        || TitlesBox.IsChecked == true != _saved.IncludeTaskTitles || FullTitlesBox.IsChecked == true != _saved.IncludeFullReportTaskTitles || ChatTasksBox.IsChecked == true != _saved.AllowChatTasks || SelectedFormat != _saved.ReportFormat);
    private void DraftChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        UpdateBadge();
        if (HasDraft) StatusText.Text = "设置待保存；当前连接仍使用上次配置。点击保存并连接应用更改。";
    }
    private void UpdateBadge() => ConnectionBadge.Text = _connecting ? "连接中" : _busy ? "处理中" : HasDraft ? "待保存" : _connected ? (_saved.OwnerOpenId.Length == 0 ? "待绑定" : "已就绪") : _saved.Enabled ? "未连接" : "未启用";
    private void UpdateFormatHint() => FormatHint.Text = SelectedFormat switch
    {
        QqReportFormat.Image => "本机渲染带图表的分页 PNG，直接上传 QQ，不用公开图床；最多12页。",
        QqReportFormat.MarkdownFile => "发送可下载的 UTF-8 .md 文件，适合较长报告。",
        _ => "直接在 QQ 展示标题与列表；自动推送最多12条，单次查询最多4条，长报告建议选 .md 文件。",
    };
    private void Connect_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "connect");
    private void Enable_Click(object s, RoutedEventArgs e) { if (EnableBox.IsChecked != true) ActionRequested?.Invoke(this, "stop"); }
    private void Stop_Click(object s, RoutedEventArgs e) { EnableBox.IsChecked = false; ActionRequested?.Invoke(this, "stop"); }
    private void Bind_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "bind");
    private void Test_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "test");
    private void Unbind_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "unbind");
    private void FormatTest_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "format-test");
}
