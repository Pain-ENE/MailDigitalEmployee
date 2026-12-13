using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private PromotionPasswordStore _workspacePasswordStore = new();
    private readonly DispatcherTimer _workspaceLockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _workspaceLocked = true;
    private bool _lockSetup;
    private bool _unlockInProgress;
    private long _unlockedAt;
    private long _lockEpoch;

    private void InitializeWorkspaceLock()
    {
        _lockSetup = !_workspacePasswordStore.Exists;
        RefreshLockPrompt();
        if (_diagnosticMode)
        {
            _workspaceLocked = false;
            WorkspaceContent.IsEnabled = true;
            WorkspaceContent.Visibility = Visibility.Visible;
            WorkspaceLockScreen.Visibility = Visibility.Collapsed;
            return;
        }
        _workspaceLockTimer.Tick += (_, _) => CheckWorkspaceIdle(IdleLockPolicy.ComputerIdle());
        Loaded += (_, _) => { _workspaceLockTimer.Start(); WorkspacePasswordInput.Focus(); };
        SystemEvents.SessionSwitch += WorkspaceSessionSwitch;
        SystemEvents.PowerModeChanged += WorkspacePowerModeChanged;
        Closed += (_, _) =>
        {
            _workspaceLockTimer.Stop();
            SystemEvents.SessionSwitch -= WorkspaceSessionSwitch;
            SystemEvents.PowerModeChanged -= WorkspacePowerModeChanged;
        };
    }

    private void RefreshLockPrompt()
    {
        WorkspaceLockTitle.Text = _lockSetup ? "为工作区设置密码" : "邮箱助手已锁定";
        WorkspaceLockExplanation.Text = _lockSetup ? "设置 8 至 128 位密码，保护邮箱和待办。\n后台服务照常运行。" : "后台照常运行，解锁后继续工作。";
        WorkspacePasswordConfirmation.Visibility = _lockSetup ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceUnlockButton.Content = _lockSetup ? "设置密码并进入" : "解锁";
    }

    private void CheckWorkspaceIdle(TimeSpan computerIdle)
    {
        if (!_workspaceLocked && IdleLockPolicy.ShouldLock(_settings.AutoLockMinutes, computerIdle,
            TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - _unlockedAt)))) LockWorkspace();
    }

    private void WorkspaceSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.RemoteDisconnect
            or SessionSwitchReason.ConsoleDisconnect)
            Dispatcher.InvokeAsync(LockWorkspace, DispatcherPriority.Send);
    }

    private void WorkspacePowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume) Dispatcher.InvokeAsync(LockWorkspace, DispatcherPriority.Send);
    }

    private void LockWorkspace()
    {
        _workspaceLocked = true;
        _lockEpoch++;
        // Collapse and disable the actual content instead of blurring it. This hides private
        // text and blocks ordinary control invocation without changing background workers.
        WorkspaceContent.IsEnabled = false;
        WorkspaceContent.Visibility = Visibility.Collapsed;
        WorkspaceLockScreen.Visibility = Visibility.Visible;
        CloseActivityPanel(restoreFocus:false);
        _trayMenu?.Dismiss();
        foreach (Window child in OwnedWindows.Cast<Window>().ToArray()) child.Close();
        PrivateDialogShield.Dismiss(this);
        WorkspacePasswordInput.Clear(); WorkspacePasswordConfirmInput.Clear(); WorkspaceLockError.Text = "";
        RefreshLockPrompt();
        if (IsVisible) { Keyboard.ClearFocus(); WorkspacePasswordInput.Focus(); }
    }

    private async void UnlockWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (_unlockInProgress || !_workspaceLocked) return;
        _unlockInProgress = true;
        var epoch = _lockEpoch;
        WorkspaceUnlockButton.IsEnabled = false;
        WorkspacePasswordInput.IsEnabled = false; WorkspacePasswordConfirmInput.IsEnabled = false;
        WorkspaceLockError.Text = "";
        try
        {
            var password = WorkspacePasswordInput.Password;
            if (_lockSetup)
            {
                if (password != WorkspacePasswordConfirmInput.Password) throw new InvalidOperationException("两次输入的密码不一致。");
                await _workspacePasswordStore.CreateAsync(password);
                _lockSetup = false;
                RefreshLockPrompt();
            }
            else if (!await _workspacePasswordStore.VerifyAsync(password))
            {
                WorkspaceLockError.Text = "密码不正确，请重新输入。";
                return;
            }
            // A workstation lock or suspend during verification must invalidate this attempt.
            if (epoch != _lockEpoch) return;
            _unlockedAt = Environment.TickCount64;
            _workspaceLocked = false;
            WorkspaceContent.IsEnabled = true;
            WorkspaceLockScreen.Visibility = Visibility.Collapsed;
            WorkspaceContent.Visibility = Visibility.Visible;
            SearchBox.Focus();
        }
        catch (InvalidOperationException ex) { WorkspaceLockError.Text = ex.Message; }
        catch { WorkspaceLockError.Text = "无法验证本机密码记录。工作区保持锁定，请检查原有密码记录。"; }
        finally
        {
            WorkspacePasswordInput.Clear(); WorkspacePasswordConfirmInput.Clear();
            WorkspaceUnlockButton.IsEnabled = true;
            WorkspacePasswordInput.IsEnabled = true; WorkspacePasswordConfirmInput.IsEnabled = true;
            _unlockInProgress = false;
            if (_workspaceLocked) WorkspacePasswordInput.Focus();
        }
    }

    private void WorkspacePassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; UnlockWorkspace_Click(sender, new RoutedEventArgs()); }
    }
    private void LockNow_Click(object sender, RoutedEventArgs e) => LockWorkspace();
    private void HideLockedWorkspace_Click(object sender, RoutedEventArgs e) { if (_tray is not null) Hide(); else WindowState = WindowState.Minimized; }
    private void ChangeWorkspacePassword_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceLocked) return;
        new PromotionAccessWindow(_workspacePasswordStore, setup: false, changePassword: true) { Owner = this }.ShowDialog();
    }
}
