using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MailDigitalEmployee.App.Services;

public static class UiMotion
{
    // Navigation is immediate. Fading an entire data-heavy page from zero makes the
    // compositor redraw the full subtree and can leave a blank frame on remote desktops.
    public static void SwitchPage(FrameworkElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        element.RenderTransform = Transform.Identity;
    }
    public static void Enter(FrameworkElement element)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var transform = new TranslateTransform();
        element.RenderTransform = transform;
        var duration = TimeSpan.FromMilliseconds(180);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration));
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, duration)
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
}
