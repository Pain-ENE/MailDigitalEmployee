using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using MailDigitalEmployee.App.Models;
using Microsoft.Win32;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private static readonly Uri DarkThemeSource = new("pack://application:,,,/MailDigitalEmployee.App;component/DarkTheme.xaml");
    private ResourceDictionary? _darkTheme;
    private bool _usesDarkAppearance;
    private bool _appearanceReady;

    private void InitializeAppearance()
    {
        _appearanceReady = true;
        ApplyAppearance(_settings.Appearance);
        SourceInitialized += (_, _) => ApplyTitleBarAppearance();
        SystemEvents.UserPreferenceChanged += SystemAppearanceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= SystemAppearanceChanged;
    }

    private void SystemAppearanceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            var choice = SettingsOverlay.Visibility == Visibility.Visible ? ReadAppearance() : _settings.Appearance;
            ApplyAppearance(choice);
        });
    }

    private AppearancePreference ReadAppearance() => AppearanceBox.SelectedIndex switch
    {
        1 => AppearancePreference.Light,
        2 => AppearancePreference.Dark,
        _ => AppearancePreference.System,
    };

    private void AppearanceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_appearanceReady) ApplyAppearance(ReadAppearance());
    }

    private void ApplyAppearance(AppearancePreference preference)
    {
        if (Application.Current is null) return;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var dark = !SystemParameters.HighContrast && (preference == AppearancePreference.Dark ||
            preference == AppearancePreference.System && TrayMenuWindow.UsesDarkAppearance());
        if (dark == _usesDarkAppearance) return;
        if (dark) dictionaries.Add(_darkTheme ??= new ResourceDictionary { Source = DarkThemeSource });
        else if (_darkTheme is not null) dictionaries.Remove(_darkTheme);
        _usesDarkAppearance = dark;
        ApplyTitleBarAppearance();
    }

    private void ApplyTitleBarAppearance()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
        var window = new WindowInteropHelper(this).Handle;
        if (window == IntPtr.Zero) return;
        var enabled = _usesDarkAppearance ? 1 : 0;
        _ = DwmSetWindowAttribute(window, 20, ref enabled, sizeof(int));
    }

    private static void SetConnectionStatusBrush(TextBlock label, System.Windows.Shapes.Shape dot, string brush)
    {
        label.SetResourceReference(TextBlock.ForegroundProperty, brush);
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
