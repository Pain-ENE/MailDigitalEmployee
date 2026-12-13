using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace MailDigitalEmployee.App;

public partial class TrayMenuWindow : Window
{
    public event EventHandler<string>? ActionInvoked;
    private bool _closed;
    private bool _closing;
    public TrayMenuWindow(bool? darkAppearance = null, bool? highContrast = null)
    {
        InitializeComponent();
        var contrast=highContrast??SystemParameters.HighContrast;
        var dark=darkAppearance??UsesDarkAppearance();
        if(contrast)
        {
            Resources["TraySurfaceBrush"]=SystemColors.WindowBrush;Resources["TrayInkBrush"]=SystemColors.WindowTextBrush;
            Resources["TrayMutedBrush"]=SystemColors.WindowTextBrush;Resources["TrayHoverBrush"]=SystemColors.ControlBrush;
            Resources["TrayFocusBrush"]=SystemColors.HighlightBrush;Resources["TrayHairlineBrush"]=SystemColors.WindowTextBrush;Surface.Effect=null;
        }
        else if(dark)
        {
            foreach(var pair in new[]{("TraySurfaceBrush","#25262C"),("TrayInkBrush","#F5F5F7"),("TrayMutedBrush","#B6B8C1"),("TrayHoverBrush","#393B43"),("TrayHairlineBrush","#30FFFFFF"),("TrayFocusBrush","#9CAEB1")})
                Resources[pair.Item1]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Item2));
        }
        Closing+=(_,_)=>_closing=true;Deactivated+=(_,_)=>Dismiss();Closed+=(_,_)=>_closed=true;
    }
    internal static bool UsesDarkAppearance()
    {
        try{using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");return key?.GetValue("AppsUseLightTheme") is int value&&value==0;}catch{return false;}
    }
    public void SetStatus(string runtime,string mode,int pending)
    {RuntimeText.Text=runtime;ModeText.Text=$"{mode} · 待完成 {pending} 项";}
    public void SetLockedState()
    {
        RuntimeText.Text = "已锁定 · 后台运行中";
        ModeText.Text = "解锁后查看工作区";
        SettingsButton.IsEnabled = false;
        TrayLockButton.Visibility = Visibility.Collapsed;
    }
    public void ShowAtCursor()
    {
        var cursor=System.Windows.Forms.Cursor.Position;
        Opacity=0;Show();
        var handle=new WindowInteropHelper(this).Handle;
        SetWindowPos(handle,new IntPtr(-1),cursor.X,cursor.Y,0,0,0x0011);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
        {
            if(_closed||_closing)return;
            UpdateLayout();
            var area=System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
            if(GetWindowRect(handle,out var rect))
            {
                var point=PlaceWithin(new Rect(area.X,area.Y,area.Width,area.Height),new Point(cursor.X,cursor.Y),new Size(rect.Right-rect.Left,rect.Bottom-rect.Top));
                SetWindowPos(handle,new IntPtr(-1),(int)point.X,(int)point.Y,0,0,0x0011);
            }
            Opacity=1;Activate();OpenButton.Focus();
            if(SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast)BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(120)));
        }));
    }
    public static Point PlaceWithin(Rect area,Point anchor,Size size)
        =>new(Math.Clamp(anchor.X-size.Width+12,area.Left,Math.Max(area.Left,area.Right-size.Width)),Math.Clamp(anchor.Y-size.Height-8,area.Top,Math.Max(area.Top,area.Bottom-size.Height)));
    public void Dismiss(){if(_closed||_closing)return;_closing=true;Close();}
    private void Dismiss_Click(object sender,RoutedEventArgs e)=>Dismiss();
    private void Action_Click(object sender,RoutedEventArgs e)
    {if(sender is Button{Tag:string action}){Dismiss();ActionInvoked?.Invoke(this,action);}}
    private void Menu_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){Dismiss();e.Handled=true;return;}
        if(e.Key==Key.OemComma&&Keyboard.Modifiers==ModifierKeys.Control){Dismiss();ActionInvoked?.Invoke(this,"settings");e.Handled=true;return;}
        if(e.Key is Key.Up or Key.Down)
        {
            var rows=new[]{OpenButton,SettingsButton,TrayLockButton,QuitButton}.Where(x=>x.IsEnabled&&x.Visibility==Visibility.Visible).ToArray();var index=Array.FindIndex(rows,x=>x.IsKeyboardFocused);
            rows[index<0?(e.Key==Key.Down?0:rows.Length-1):(index+(e.Key==Key.Down?1:rows.Length-1)+rows.Length)%rows.Length].Focus();e.Handled=true;
        }
    }
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
}
