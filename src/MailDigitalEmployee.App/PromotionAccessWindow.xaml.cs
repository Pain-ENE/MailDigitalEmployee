using System.Windows;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class PromotionAccessWindow : Window
{
    private readonly PromotionPasswordStore _store;
    private readonly bool _setup;
    private readonly bool _changePassword;
    internal string EnteredPassword => PasswordInput.Password;
    public PromotionAccessWindow(PromotionPasswordStore store, bool setup, bool changePassword = false)
    {
        InitializeComponent();
        _store = store;
        _setup = setup;
        _changePassword = changePassword;
        AccessTitle.Text = changePassword ? "修改解锁密码" : setup ? "设置解锁密码" : "解锁邮箱助手";
        AccessExplanation.Text = setup
            ? "设置 8 至 128 位密码，保护本机工作区。请妥善保存。"
            : changePassword ? "验证当前密码后设置新密码。接入配置和待办记录保持不变。" : "输入密码后继续工作。";
        PasswordLabel.Text = changePassword ? "当前密码" : "解锁密码";
        ConfirmationLabel.Text = changePassword ? "新密码" : "再次输入密码";
        ConfirmationPanel.Visibility = setup || changePassword ? Visibility.Visible : Visibility.Collapsed;
        NewConfirmationPanel.Visibility = changePassword ? Visibility.Visible : Visibility.Collapsed;
        ContinueButton.Content = changePassword ? "保存新密码" : setup ? "设置密码" : "解锁";
        Loaded += (_, _) => PasswordInput.Focus();
    }

    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        ContinueButton.IsEnabled = false;
        AccessMessage.Text = "";
        try
        {
            if (_changePassword)
            {
                if (ConfirmationInput.Password != NewConfirmationInput.Password) throw new InvalidOperationException("两次输入的新密码不一致。");
                await _store.ChangeAsync(PasswordInput.Password, ConfirmationInput.Password);
            }
            else if (_setup)
            {
                if (PasswordInput.Password != ConfirmationInput.Password) throw new InvalidOperationException("两次输入的密码不一致。");
                await _store.CreateAsync(PasswordInput.Password);
            }
            else if (!await _store.VerifyAsync(PasswordInput.Password))
            {
                AccessMessage.Text = "密码不正确。";
                PasswordInput.Clear();
                return;
            }
            if (IsVisible) DialogResult = true;
        }
        catch (InvalidOperationException ex) { AccessMessage.Text = ex.Message; }
        catch { AccessMessage.Text = "无法验证本机密码记录，请检查原有密码记录。"; }
        finally { ContinueButton.IsEnabled = true; PasswordInput.Clear(); ConfirmationInput.Clear(); NewConfirmationInput.Clear(); }
    }
}
