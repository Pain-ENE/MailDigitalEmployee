using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MailDigitalEmployee.Setup;

internal static class Program
{
    private static string ProductKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + DistributionEdition.ProductId;
    internal static string ShortcutName => "邮件数字员工";
    private static string Version => typeof(Program).Assembly.GetName().Version!.ToString(3);
    private const string ManifestName="installed-files.json";
    [STAThread]
    private static void Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--verify-payload"){VerifyPayload(args[1]);return;}
        if (args.Length > 0 && args[0] == "--silent")
        {
            Environment.ExitCode = SilentInstall(args);
            return;
        }
        var capture=args.Length==2&&args[0]=="--capture-installer";
        var app=new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/MailDigitalEmployee.Setup;component/Theme.xaml")});
        var previous=capture?null:ReadPreviousDirectory();
        var window=new Window{Title=DistributionEdition.DisplayName+" 安装",Width=680,Height=490,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=new SolidColorBrush(Color.FromRgb(0xF7,0xF7,0xFA)),FontFamily=new FontFamily("Segoe UI Variable, Microsoft YaHei UI"),FontSize=13};
        var panel=new StackPanel{Margin=new Thickness(30)};
        panel.Children.Add(new TextBlock{Text="安装"+DistributionEdition.DisplayName,FontSize=26,FontWeight=FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text="可选择安装位置，升级保留配置、微软登录和待办记录。",Foreground=Brushes.DimGray,Margin=new Thickness(0,12,0,22)});
        panel.Children.Add(new TextBlock{Text="安装文件夹",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,8)});
        var pathRow=new Grid();pathRow.ColumnDefinitions.Add(new ColumnDefinition());pathRow.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var pathBox=new TextBox{Text=InstallerPaths.InitialDirectory(previous),Padding=new Thickness(10,8,10,8),MinHeight=36,VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(pathBox,"安装文件夹路径");
        var browse=new Button{Content="浏览…",Padding=new Thickness(14,8,14,8),Margin=new Thickness(10,0,0,0)};Grid.SetColumn(browse,1);
        pathRow.Children.Add(pathBox);pathRow.Children.Add(browse);panel.Children.Add(pathRow);
        panel.Children.Add(new TextBlock{Text="浏览选择磁盘或父文件夹，会自动补上 MailDigitalEmployee；选择已有安装目录则直接复用。也可手动输入完整路径。",Foreground=Brushes.DimGray,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,14)});
        var dataPath = InstallerPaths.DataDirectory;
        var data=new TextBlock{Text="配置与待办记录始终保留在：\n"+dataPath,Foreground=Brushes.DimGray,FontSize=12,TextWrapping=TextWrapping.Wrap};panel.Children.Add(data);
        var status=new TextBlock{Text="请选择有写入权限的位置，无需更改原有配置。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,16,0,0)};panel.Children.Add(status);
        var install=new Button{Content="安装并启动",Background=new SolidColorBrush(Color.FromRgb(0x10,0x7F,0x70)),Foreground=Brushes.White,Padding=new Thickness(18,10,18,10),Margin=new Thickness(0,18,0,0),HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(install);
        if(capture)
        {
            window.ShowInTaskbar=false;window.ShowActivated=false;
            pathBox.Text=InstallerPaths.FromBrowseSelection(@"D:\");
            window.ContentRendered+=async(_,_)=>{await Task.Delay(250);window.UpdateLayout();var bitmap=new RenderTargetBitmap(680,490,96,96,PixelFormats.Pbgra32);bitmap.Render(window);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using(var output=File.Create(Path.GetFullPath(args[1])))png.Save(output);window.Close();};
        }
        browse.Click+=(_,_)=>
        {
            var dialog=new OpenFolderDialog{Title="选择安装文件夹",Multiselect=false};
            try{var initial=Path.GetFullPath(Environment.ExpandEnvironmentVariables(pathBox.Text));if(Directory.Exists(initial))dialog.InitialDirectory=initial;else if(Directory.Exists(Path.GetDirectoryName(initial)))dialog.InitialDirectory=Path.GetDirectoryName(initial)!;}catch(ArgumentException){}catch(NotSupportedException){}
            if(dialog.ShowDialog(window)==true)
            {
                try{pathBox.Text=InstallerPaths.FromBrowseSelection(dialog.FolderName);status.Text="最终安装位置："+pathBox.Text;}
                catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException){status.Text="所选位置不可用："+ex.Message;}
            }
        };
        pathBox.LostKeyboardFocus+=(_,_)=>
        {
            try{pathBox.Text=InstallerPaths.FromTypedPath(pathBox.Text);}
            catch(Exception ex)when(ex is ArgumentException or InvalidOperationException or NotSupportedException){status.Text="安装路径需调整："+ex.Message;}
        };
        var installing=false;
        window.Closing+=(_,e)=>{if(installing)e.Cancel=true;};
        install.Click+=async(_,_)=>
        {
            if(Process.GetProcessesByName("MailDigitalEmployee.App").Length>0){MessageBox.Show(window,"请先从托盘退出邮箱助手，再点击安装。","安装提示");return;}
            string directory;
            try{directory=InstallerPaths.ValidateDestination(InstallerPaths.FromTypedPath(pathBox.Text));}
            catch(Exception ex){status.Text="安装路径需调整："+ex.Message;return;}
            pathBox.Text=directory;installing=true;install.IsEnabled=false;browse.IsEnabled=false;pathBox.IsEnabled=false;status.Text="正在安装，请稍候…";
            try
            {
                await Task.Run(()=>{ExtractPayload(directory);WriteUninstaller(directory);});
                RegisterInstallation(directory);
                status.Text="安装完成，正在启动。";
                if(!string.IsNullOrWhiteSpace(previous)&&!InstallerPaths.Same(previous,directory))
                {
                    var retired=RetireOldUninstaller(previous,directory);
                    MessageBox.Show(window,"安装位置已更改。旧目录未自动删除；新快捷方式已指向新位置，配置与记录保持不变。\n"+(retired?"请通过 Windows 应用列表卸载当前版本。":"请勿运行旧目录的旧版卸载脚本，请通过 Windows 应用列表卸载当前版本。"),"安装完成");
                }
                Process.Start(new ProcessStartInfo(Path.Combine(directory,"MailDigitalEmployee.App.exe")){UseShellExecute=true});installing=false;window.Close();
            }
            catch(Exception ex){status.Text="安装未完成："+(ex is UnauthorizedAccessException?"该位置没有写入权限，请改选其他文件夹。":ex.Message);installing=false;install.IsEnabled=true;browse.IsEnabled=true;pathBox.IsEnabled=true;}
        };
        window.Content=panel;app.Run(window);
    }
    // Unattended install is per-user, never terminates another process or launches the mail client.
    private static int SilentInstall(string[] args)
    {
        if (args.Length != 1) return 2;
        try
        {
            if (Process.GetProcessesByName("MailDigitalEmployee.App").Length > 0) return 10;
            var previous = ReadPreviousDirectory();
            var directory = InstallerPaths.ValidateDestination(string.IsNullOrWhiteSpace(previous)
                ? InstallerPaths.DefaultDirectory : previous);
            if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any() &&
                !File.Exists(Path.Combine(directory, ManifestName))) return 11;
            ExtractPayload(directory);
            WriteUninstaller(directory);
            RegisterInstallation(directory);
            return 0;
        }
        catch (InvalidOperationException) { return 11; }
        catch { return 12; }
    }

    private static void RegisterInstallation(string directory)
    {
        CreateShortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),directory);
        var menu=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),ShortcutName);Directory.CreateDirectory(menu);CreateShortcut(menu,directory);
        using(var key=Registry.CurrentUser.CreateSubKey(ProductKey))
        {
            key.SetValue("DisplayName",DistributionEdition.DisplayName);key.SetValue("DisplayVersion",Version);key.SetValue("Publisher","邮箱助手");key.SetValue("InstallLocation",directory);
            key.SetValue("UninstallString",$"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(directory,"Uninstall.ps1")}\"");
            key.SetValue("DisplayIcon",Path.Combine(directory,"MailDigitalEmployee.App.exe"));key.SetValue("NoModify",1,RegistryValueKind.DWord);key.SetValue("NoRepair",1,RegistryValueKind.DWord);
        }
        RetireReplacedDemoRegistration(directory);
        // Preserve the existing startup preference, but refresh its executable location.
        using(var run=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true))
            if(run?.GetValue(DistributionEdition.ProductId) is not null)run.SetValue(DistributionEdition.ProductId,$"\"{Path.Combine(directory,"MailDigitalEmployee.App.exe")}\" --autostart");
    }

    private const string LegacyDemoKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MailDigitalEmployee.Demo";
    private static string? ReadPreviousDirectory()
    {
        using var key=Registry.CurrentUser.OpenSubKey(ProductKey);
        if (key?.GetValue("InstallLocation") is string normal) return normal;
        using var demo=Registry.CurrentUser.OpenSubKey(LegacyDemoKey);
        return demo?.GetValue("InstallLocation") as string;
    }
    private static void RetireReplacedDemoRegistration(string current)
    {
        using (var legacy=Registry.CurrentUser.OpenSubKey(LegacyDemoKey))
        {
            if (legacy?.GetValue("InstallLocation") is not string old || !InstallerPaths.Same(old,current)) return;
        }
        Registry.CurrentUser.DeleteSubKeyTree(LegacyDemoKey, throwOnMissingSubKey: false);
        using var run=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true);
        var executable=Path.Combine(current,"MailDigitalEmployee.App.exe");
        if (run?.GetValue("MailDigitalEmployee.Demo") is string command && command.StartsWith("\""+executable+"\"",StringComparison.OrdinalIgnoreCase))
            run.DeleteValue("MailDigitalEmployee.Demo",false);
    }
    internal static bool RetireOldUninstaller(string previous,string current)
    {
        try
        {
            var old=InstallerPaths.ValidateDestination(previous);var script=Path.Combine(old,"Uninstall.ps1");
            InstallerPaths.EnsureNoLinks(script);
            if(!InstallerPaths.Same(old,current)&&File.Exists(Path.Combine(old,"MailDigitalEmployee.App.exe"))&&File.Exists(script))File.Copy(Path.Combine(current,"Uninstall.ps1"),script,true);
            return true;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException){return false;}
    }
    private static void ExtractPayload(string destination)
    {
        InstallerPaths.EnsureNoLinks(destination);
        Directory.CreateDirectory(destination);
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("MailDigitalEmployee.Payload")!;
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination))+Path.DirectorySeparatorChar;
        foreach(var entry in zip.Entries)
        {
            var path=Path.GetFullPath(Path.Combine(root,entry.FullName));
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("安装文件路径无效。");
            InstallerPaths.EnsureNoLinks(path.TrimEnd(Path.DirectorySeparatorChar));
        }
        foreach(var entry in zip.Entries)
        {
            var path=Path.GetFullPath(Path.Combine(root,entry.FullName));
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("安装文件路径无效。");
            if(entry.FullName.EndsWith('/')){Directory.CreateDirectory(path);continue;}
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);entry.ExtractToFile(path,true);
        }
        if(!File.Exists(Path.Combine(root,"MailDigitalEmployee.App.exe")))throw new InvalidDataException("安装包缺少主程序。");
    }
    private static void WriteUninstaller(string destination)
    {
        InstallerPaths.EnsureNoLinks(Path.Combine(destination,"Uninstall.ps1"));InstallerPaths.EnsureNoLinks(Path.Combine(destination,ManifestName));
        using(var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("MailDigitalEmployee.Uninstall")!)
        using(var reader=new StreamReader(source,Encoding.UTF8))
        {
            var script = reader.ReadToEnd();
            File.WriteAllText(Path.Combine(destination,"Uninstall.ps1"),script,new UTF8Encoding(true));
        }
        using var payload=Assembly.GetExecutingAssembly().GetManifestResourceStream("MailDigitalEmployee.Payload")!;
        using var zip=new ZipArchive(payload,ZipArchiveMode.Read);
        var files=zip.Entries.Where(x=>!x.FullName.EndsWith('/')).Select(x=>x.FullName.Replace('/','\\')).Append("Uninstall.ps1").Append(ManifestName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        File.WriteAllText(Path.Combine(destination,ManifestName),JsonSerializer.Serialize(new{Product=DistributionEdition.ProductId,Version,InstallDirectory=Path.GetFullPath(destination),Files=files},new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(true));
    }
    private static void CreateShortcut(string folder,string installDirectory)
    {
        var type=Type.GetTypeFromProgID("WScript.Shell")!;dynamic shell=Activator.CreateInstance(type)!;object? shortcutObject=null;
        try{dynamic shortcut=shell.CreateShortcut(Path.Combine(folder,ShortcutName+".lnk"));shortcutObject=shortcut;shortcut.TargetPath=Path.Combine(installDirectory,"MailDigitalEmployee.App.exe");shortcut.WorkingDirectory=installDirectory;shortcut.Save();}
        finally{if(shortcutObject is not null)System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcutObject);System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
    }
    private static void VerifyPayload(string path)
    {
        var testDirectory=Path.GetFullPath(path);var tempRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))+Path.DirectorySeparatorChar;
        if(!testDirectory.StartsWith(tempRoot,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("校验目录必须位于临时子目录。");
        InstallerVerification.Run(testDirectory,ExtractPayload,WriteUninstaller,CreateShortcut);
    }
}
