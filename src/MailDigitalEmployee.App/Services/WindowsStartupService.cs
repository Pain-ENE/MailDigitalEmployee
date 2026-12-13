using Microsoft.Win32;

namespace MailDigitalEmployee.App.Services;

public static class WindowsStartupService
{
    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled)
        {
            var path = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径。");
            key.SetValue(DistributionEdition.ProductId, $"\"{path}\" --autostart");
        }
        else key.DeleteValue(DistributionEdition.ProductId, throwOnMissingValue: false);
    }
}
