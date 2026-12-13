using System.Windows;
using System.Windows.Controls;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class QuantumConnectionView : UserControl
{
    private QuantumNotificationSettings _saved = new();
    private bool _loading, _connected, _busy;
    public event EventHandler<string>? ActionRequested;
    public QuantumConnectionView()
    {
        InitializeComponent();
        foreach (var box in new[] { EnabledBox, OrdinaryBox, ReportsBox, SecurityBox, TitlesBox, ChatTasksBox }) { box.Checked += Changed; box.Unchecked += Changed; }
        AppIdBox.TextChanged += (_, _) => Changed(this, new()); SecretBox.PasswordChanged += Changed;
        Configure(new()); SetState(false, "尚未连接");
    }
    public void Configure(QuantumNotificationSettings s)
    {
        _loading = true; _saved = s;
        EnabledBox.IsChecked = s.Enabled; AppIdBox.Text = s.AppId; SecretBox.Password = s.AppSecret;
        OrdinaryBox.IsChecked = s.AllowOrdinaryMessages; ReportsBox.IsChecked = s.PushReports;
        SecurityBox.IsChecked = s.PushSecurityAlerts; TitlesBox.IsChecked = s.IncludeFullReportTaskTitles; ChatTasksBox.IsChecked = s.AllowChatTasks;
        OwnerText.Text = s.OwnerId.Length == 0 ? "未绑定 · 不会发送工作数据" : "已绑定本人 · 标识 …" + s.OwnerId[^Math.Min(6, s.OwnerId.Length)..];
        BindingPanel.Visibility = Visibility.Collapsed; CodeBox.Clear(); _loading = false; RefreshButtons();
    }
    public QuantumNotificationSettings ReadSettings(bool validate = true)
    {
        var s = new QuantumNotificationSettings { Enabled = EnabledBox.IsChecked == true, AppId = AppIdBox.Text.Trim(), AppSecret = SecretBox.Password.Trim(),
            AllowOrdinaryMessages = OrdinaryBox.IsChecked == true, PushReports = ReportsBox.IsChecked == true,
            PushSecurityAlerts = SecurityBox.IsChecked == true, IncludeFullReportTaskTitles = TitlesBox.IsChecked == true, AllowChatTasks = ChatTasksBox.IsChecked == true };
        if (s.AppId == _saved.AppId && s.AppSecret == _saved.AppSecret) s.OwnerId = _saved.OwnerId;
        if (validate && s.Enabled) QuantumImApi.Validate(s); return s;
    }
    public QuantumNotificationSettings ReadForGeneralSave(out string warning)
    {
        var s = ReadSettings(validate: false); warning = "";
        if (s.Enabled)
        {
            try { QuantumImApi.Validate(s); }
            catch (InvalidOperationException ex)
            {
                s.Enabled = false;
                warning = "量子密信已保存为停用草稿，不影响其他设置。" + ex.Message;
            }
        }
        return s;
    }
    public bool HasDraft => !_loading && (EnabledBox.IsChecked == true != _saved.Enabled || AppIdBox.Text.Trim() != _saved.AppId || SecretBox.Password.Trim() != _saved.AppSecret
        || OrdinaryBox.IsChecked == true != _saved.AllowOrdinaryMessages || ReportsBox.IsChecked == true != _saved.PushReports
        || SecurityBox.IsChecked == true != _saved.PushSecurityAlerts || TitlesBox.IsChecked == true != _saved.IncludeFullReportTaskTitles || ChatTasksBox.IsChecked == true != _saved.AllowChatTasks);
    public void SetState(bool connected, string text) { _connected = connected; StatusText.Text = text; RefreshButtons(); }
    public void SetReceiveStatus(string? text = null)
    {
        ReceiveText.Text = text is null
            ? "本次连接尚无接收记录。可从电脑或手机端私聊发送“周报”，观察此处变化。"
            : $"{WorkSummaryService.Now:HH:mm:ss} · {text}";
    }
    public void ShowConnectionProgress(string text)
    {
        SetState(false, text); ConnectButton.Content = "正在连接…";
    }
    public void SetBusy(bool busy)
    {
        _busy = busy;
        foreach (var c in new Control[] { EnabledBox, AppIdBox, SecretBox, OrdinaryBox, ReportsBox, SecurityBox, TitlesBox, ChatTasksBox, ConnectButton, StopButton }) c.IsEnabled = !busy;
        ConnectButton.Content = busy ? "正在处理…" : "保存并连接"; RefreshButtons();
    }
    private void RefreshButtons()
    {
        Badge.Text = _busy ? "处理中" : HasDraft ? "待保存" : !_saved.Enabled ? "未启用" : !_connected ? "未连接" : _saved.OwnerId.Length == 0 ? "待绑定" : !_saved.AllowOrdinaryMessages ? "外发已暂停" : "已就绪";
        BindButton.IsEnabled = !_busy && !HasDraft && _connected && _saved.AllowOrdinaryMessages && _saved.OwnerId.Length == 0;
        TestButton.IsEnabled = !_busy && !HasDraft && _connected && _saved.AllowOrdinaryMessages && _saved.OwnerId.Length > 0;
        UnbindButton.IsEnabled = !_busy && _saved.OwnerId.Length > 0;
    }
    private void Changed(object sender, RoutedEventArgs e) { if (_loading) return; RefreshButtons(); if (HasDraft) StatusText.Text = "有未保存的更改，连接仍使用上次配置。停用服务会立即停止后续发送。"; }
    public void ShowBindingCode(string code) { CodeBox.Text = "绑定 " + code; BindingPanel.Visibility = Visibility.Visible; BindingPanel.BringIntoView(); }
    public void ShowFeedback(string text) => Feedback.Text = text;
    private void Connect_Click(object s, RoutedEventArgs e)
    {
        if (_busy) return;
        // An explicit connect action starts the service. Saving general settings still respects
        // the switch, and this never grants plaintext or task-title sharing permission.
        EnabledBox.IsChecked = true;
        ActionRequested?.Invoke(this, "connect");
    }
    private void Enable_Click(object s, RoutedEventArgs e) { if (EnabledBox.IsChecked != true) ActionRequested?.Invoke(this, "stop"); }
    private void Stop_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "stop");
    private void Bind_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "bind");
    private void Test_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "test");
    private void Unbind_Click(object s, RoutedEventArgs e) => ActionRequested?.Invoke(this, "unbind");
}
