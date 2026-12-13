using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private void RefreshSetupAppearance()
    {
        var mailConfigured = _settings.Mail.IsConfigured();
        MailSetupSummary.Text = mailConfigured ? "邮箱配置已保存" : "填写邮箱地址与 IMAP 授权码";
        RefreshInboxButton.Content = !mailConfigured ? "连接邮箱" : _settings.Model.IsEnabled() ? "刷新并分析" : "刷新邮件";
        if (!_settings.Model.IsEnabled())
        {
            ModelStatusText.Text = _settings.Model.Enabled == true ? "待配置" : "未启用";
            SetConnectionStatusBrush(ModelStatusText, ModelStatusDot, "MutedBrush");
            ModelStatusText.ToolTip = null;
        }
        else if (ModelStatusText.Text is "未启用" or "待配置")
        {
            ModelStatusText.Text = "待检测";
        }
    }

    private void OpenSetupGuide_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "MailboxSetup.html");
            if (!File.Exists(path)) throw new FileNotFoundException();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            StatusBarText.Text = "无法打开接入指引。请在安装目录打开 MailboxSetup.html。";
        }
    }
}
