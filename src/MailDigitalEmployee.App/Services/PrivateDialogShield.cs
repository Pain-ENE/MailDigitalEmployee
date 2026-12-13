using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MailDigitalEmployee.App.Services;

internal static class PrivateDialogShield
{
    // Native file pickers/message boxes are not WPF OwnedWindows. Hide and cancel only
    // this window's owned dialogs so a timed lock cannot leave private text above the lock screen.
    public static void Dismiss(Window window)
    {
        var owner = new WindowInteropHelper(window).Handle;
        if (owner == IntPtr.Zero) return;
        EnumThreadWindows(GetCurrentThreadId(), (handle, _) =>
        {
            for (var parent = GetWindow(handle, 4); parent != IntPtr.Zero; parent = GetWindow(parent, 4))
                if (parent == owner)
                {
                    ShowWindow(handle, 0);
                    PostMessage(handle, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    break;
                }
            return true;
        }, IntPtr.Zero);
    }
    private delegate bool EnumWindowProc(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowProc callback, IntPtr state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
}
