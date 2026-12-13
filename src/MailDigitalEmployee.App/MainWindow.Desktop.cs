using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private bool TryReadSettings(out Models.AppSettings settings)
    {
        try { settings = ReadSettingsFromForm(); return true; }
        catch (Exception ex) { settings = _settings; StatusBarText.Text = $"配置需检查：{ex.Message}"; return false; }
    }
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly ObservableCollection<string> _activity = [];
    private System.Windows.Forms.NotifyIcon? _tray;
    private TrayMenuWindow? _trayMenu;
    private bool _exitRequested;
    private bool _trayHintShown;
    private bool _unreadWarning;
    private DependencyPropertyDescriptor? _statusDescriptor;

    private void InitializeDesktopExperience()
    {
        SettingsCategory_Click(new Button { Tag = "GeneralSettings" }, new RoutedEventArgs());
        _toastTimer.Tick += (_,_) => { _toastTimer.Stop(); StatusToast.Visibility = Visibility.Collapsed; };
        ActivityList.ItemsSource = _activity;
        _statusDescriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        _statusDescriptor.AddValueChanged(StatusBarText, StatusChanged);
        Loaded += (_,_) => { if (!_diagnosticMode) CreateTray(); };
        Closing += (_, e) =>
        {
            if (_diagnosticMode || _exitRequested || !_settings.MinimizeToTray || _tray is null) return;
            e.Cancel = true; Hide();
            if (!_trayHintShown) { _tray.ShowBalloonTip(2500, "邮箱助手仍在运行", "双击托盘图标返回；右键菜单可退出。", System.Windows.Forms.ToolTipIcon.Info); _trayHintShown = true; }
        };
        StateChanged += (_,_) => { if (WindowState == WindowState.Minimized && _settings.MinimizeToTray && _tray is not null) Hide(); };
        Closed += (_,_) => { _toastTimer.Stop(); _trayMenu?.Dismiss(); _tray?.Dispose(); _statusDescriptor?.RemoveValueChanged(StatusBarText, StatusChanged); };
        PreviewKeyDown += (_,e) =>
        {
            if (_workspaceLocked) return;
            if (e.Key == System.Windows.Input.Key.Escape && ActivityPanel.Visibility == Visibility.Visible)
            { CloseActivityPanel(restoreFocus: true); e.Handled=true; return; }
            if (e.Key == System.Windows.Input.Key.L && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            { LockWorkspace(); e.Handled = true; return; }
            if (e.Key == System.Windows.Input.Key.Escape) { if (SettingsOverlay.Visibility == Visibility.Visible) CloseSettings_Click(this, new RoutedEventArgs()); ActivityPanel.Visibility = Visibility.Collapsed; StatusToast.Visibility = Visibility.Collapsed; }
            if (e.Key == System.Windows.Input.Key.F5) { Refresh_Click(this, new RoutedEventArgs()); e.Handled = true; }
            if (e.Key == System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) { SearchBox.Focus(); e.Handled = true; }
        };
        PreviewMouseDown += (_,e) =>
        {
            if (ActivityPanel.Visibility==Visibility.Visible && e.OriginalSource is DependencyObject source
                && !WithinActivity(source,ActivityPanel) && !WithinActivity(source,ActivityButton))
                CloseActivityPanel(restoreFocus:false);
        };
        Deactivated += (_,_) => CloseActivityPanel(restoreFocus:false);
    }
    private void CreateTray()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/MailDigitalEmployee.App;component/Assets/App.ico"));
        if (resource is null) return;
        using var stream = resource.Stream;
        using var source = new System.Drawing.Icon(stream);
        _tray = new System.Windows.Forms.NotifyIcon { Text = WorkspaceProfile.IsDemonstration ? "邮箱助手 · 演示测试" : "邮箱助手", Icon = (System.Drawing.Icon)source.Clone(), Visible = true };
        _tray.MouseUp+=(_,e)=>{if(e.Button==System.Windows.Forms.MouseButtons.Right)Dispatcher.BeginInvoke(new Action(ShowTrayMenu));};
        _tray.DoubleClick += (_,_) => Dispatcher.Invoke(ShowFromTray);
        _tray.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            ShowFromTray();
            if (_tray?.BalloonTipTitle == "邮箱助手 · 待办提醒") TasksView_Click(this, new RoutedEventArgs());
        });
    }
    private void ShowTrayMenu()
    {
        if(_trayMenu is{IsVisible:true}){_trayMenu.Dismiss();return;}
        var menu=new TrayMenuWindow(_usesDarkAppearance);_trayMenu=menu;
        if (_workspaceLocked) menu.SetLockedState();
        else menu.SetStatus(_busy||_refreshInProgress?"正在处理…":"后台运行中",_settings.TaskMode==Models.TodoWorkspaceMode.LocalOnly?"仅本机":"本机 + 微软",_localTasks.Count(x=>x.DeletedAt is null&&x.ReportKey is null&&!x.IsCompleted));
        menu.ActionInvoked+=(_,action)=>
        {
            if(action=="quit"){_exitRequested=true;Close();}
            else if (action=="lock") { LockWorkspace(); ShowFromTray(); }
            else{ShowFromTray();if(action=="settings" && !_workspaceLocked)OpenSettings_Click(this,new RoutedEventArgs());}
        };
        menu.Closed+=(_,_)=>{if(ReferenceEquals(_trayMenu,menu))_trayMenu=null;};
        menu.ShowAtCursor();
    }
    internal void ShowFromTray() { _trayMenu?.Dismiss();Show(); WindowState = WindowState.Normal; Activate(); }
    private void StatusChanged(object? sender, EventArgs e)
    {
        var text = StatusBarText.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        _toastTimer.Stop(); StatusToast.Visibility = ActivityPanel.Visibility==Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        var progress = text.Contains("正在") || text.Contains("开始并行");
        ActivityProgress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        if (!progress)
        {
            if (_activity.FirstOrDefault()?.EndsWith(text) != true) _activity.Insert(0, $"{Services.WorkSummaryService.Now:HH:mm}  {text}");
            while (_activity.Count > 40) _activity.RemoveAt(_activity.Count - 1);
            _toastTimer.Start();
        }
        var clean = text.Replace("失败或额度不足 0", "");
        var warning = clean.Contains("失败") || clean.Contains("截断") || clean.Contains("额度不足") || System.Text.RegularExpressions.Regex.IsMatch(text, @"暂停自动重试 [1-9]");
        _unreadWarning |= warning;
        ActivityButton.Content = _unreadWarning ? "动态 · 需关注" : "动态";
        ActivityButton.ToolTip = text;
    }
    private void DismissStatus_Click(object sender, RoutedEventArgs e) { _toastTimer.Stop(); StatusToast.Visibility = Visibility.Collapsed; }
    private void Activity_Click(object sender, RoutedEventArgs e)
    {
        if (ActivityPanel.Visibility==Visibility.Visible) { CloseActivityPanel(restoreFocus:true); return; }
        ActivityPanel.Visibility=Visibility.Visible;
        _toastTimer.Stop(); StatusToast.Visibility=Visibility.Collapsed;
        _unreadWarning=false; ActivityButton.Content="动态";
        System.Windows.Automation.AutomationProperties.SetItemStatus(ActivityButton,"已展开");
        CloseActivityButton.Focus();
    }
    private void CloseActivityPanel(bool restoreFocus)
    {
        ActivityPanel.Visibility=Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetItemStatus(ActivityButton,"已收起");
        if(restoreFocus && !_workspaceLocked)ActivityButton.Focus();
    }
    private static bool WithinActivity(DependencyObject source,DependencyObject parent)
    {
        for(DependencyObject? current=source;current is not null;)
        {
            if(ReferenceEquals(current,parent))return true;
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : current is FrameworkContentElement content ? content.Parent : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }
    private void CopyAbout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value } button) return;
        try
        {
            System.Windows.Clipboard.SetText(value);
            AboutFeedback.Text = System.Windows.Automation.AutomationProperties.GetName(button)[2..] + "已复制";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            AboutFeedback.Text = "剪贴板正忙，请稍后再试。";
        }
    }
    private void SettingsCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        if (name == "DataSettings") UpdateHistoryPage();
        var botTab = name is "QqSettings" or "QuantumSettings" or "WeChatSettings" or "BotRecordsSettings" ? name : null;
        if (botTab is not null) name = "BotsSettings";
        foreach (var pane in new FrameworkElement[] { GeneralSettings, ReportSettings, MailSettings, ModelSettings, AutomationSettings, SafetySettings, BotsSettings, AboutSettings, DataSettings })
            pane.Visibility = pane.Name == name ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in SettingsNavigation.Children.OfType<Button>()) SetNavigationState(button, (string)button.Tag == name);
        SettingsFooter.Visibility = name is "AboutSettings" or "DataSettings" ? Visibility.Hidden : Visibility.Visible;
        AboutFeedback.Text = "";
        if (name == "AboutSettings")
            AboutVersion.Text = "版本 " + typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        if (name == "SafetySettings") _ = RefreshSecurityRecordsAsync();
        if (name == "BotsSettings") SelectBotSettingsTab(botTab);
        if (name == "ReportSettings") RefreshReportDeliveryStatus();
    }
    private void OpenConnectionSettings_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{Tag:string section}||section is not ("MailSettings" or "ModelSettings"))return;
        SettingsOverlay.Visibility=Visibility.Visible;
        SettingsCategory_Click(sender,e);
        (section=="MailSettings"?MailSettings:ModelSettings).ScrollToHome();
    }
}
