using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MailDigitalEmployee.Setup;

internal static class InstallerVerification
{
    private static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    public static void Run(string folder,Action<string> extract,Action<string> writeUninstaller,Action<string,string> createShortcut)
    {
        Directory.CreateDirectory(folder);
        var driveTarget = Path.Combine(@"D:\", InstallerPaths.ProductFolder);
        Check(InstallerPaths.FromBrowseSelection(@"D:\")==driveTarget,"选D盘未自动补上程序目录。");
        Check(InstallerPaths.FromTypedPath(@"D:\")==driveTarget,"手动输入盘符未自动补全。");
        Check(InstallerPaths.FromBrowseSelection(@"D:/")==driveTarget,"盘符斜杠兼容失败。");
        var parent=Path.Combine(folder,"父目录 含空格");
        var product=Path.Combine(parent,InstallerPaths.ProductFolder);
        Check(InstallerPaths.FromBrowseSelection(parent)==product,"普通父文件夹未追加程序目录。");
        Check(InstallerPaths.FromBrowseSelection(product+"\\")==product,"已有程序文件夹重复嵌套。");
        Check(InstallerPaths.FromBrowseSelection(InstallerPaths.FromBrowseSelection(parent))==product,"重复选择产生多层嵌套。");
        var custom=Path.Combine(folder,"中文 安装位置","邮件数字员工");
        Check(InstallerPaths.FromTypedPath(custom)==custom,"手动输入完整自定义路径被擅自追加。");
        Check(InstallerPaths.ValidateDestination(custom)==custom,"自定义中文/空格路径校验失败。");
        Check(InstallerPaths.InitialDirectory(custom)==custom,"未记住上次安装位置。");
        Check(InstallerPaths.InitialDirectory("relative")==InstallerPaths.DefaultDirectory,"无效旧位置没有退回默认路径。");
        foreach(var bad in new[]{"relative",@"D:relative",Path.GetPathRoot(custom)!,InstallerPaths.DataDirectory,Path.Combine(InstallerPaths.DataDirectory,"app"),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)})
        {try{InstallerPaths.Normalize(bad);throw new Exception("错误接受危险路径："+bad);}catch(InvalidOperationException){}}
        var nonempty=Path.Combine(folder,"非程序文件夹");Directory.CreateDirectory(nonempty);File.WriteAllText(Path.Combine(nonempty,"keep.txt"),"keep");
        try{InstallerPaths.ValidateDestination(nonempty);throw new Exception("错误接受含有其他文件的目录。");}catch(InvalidOperationException){}
        extract(custom);writeUninstaller(custom);File.WriteAllText(Path.Combine(custom,"user-note.txt"),"keep");
        Check(InstallerPaths.FromBrowseSelection(custom)==custom,"非默认名称的已有安装目录未被复用。");
        Check(InstallerPaths.ValidateDestination(custom)==custom,"原安装位置不能升级。");
        extract(custom);writeUninstaller(custom);
        Check(File.ReadAllText(Path.Combine(custom,"user-note.txt"))=="keep","重装误删已有文件。");
        var manifestPath=Path.Combine(custom,"installed-files.json");var original=File.ReadAllText(manifestPath);
        var demoManifest=JsonNode.Parse(original)!;demoManifest["Product"]="MailDigitalEmployee.Demo";
        File.WriteAllText(manifestPath,demoManifest.ToJsonString());
        Check(InstallerPaths.ValidateDestination(custom)==custom,"旧演示版安装目录无法升级为统一工作区。");
        File.WriteAllText(manifestPath,original);
        using(var manifest=JsonDocument.Parse(original))
        {
            Check(InstallerPaths.Same(manifest.RootElement.GetProperty("InstallDirectory").GetString()!,custom),"卸载清单位置不正确。");
            Check(!manifest.RootElement.GetProperty("Files").EnumerateArray().Any(x=>x.GetString()=="user-note.txt"),"安装器把用户文件计入卸载范围。");
        }
        VerifyUninstaller(custom,true);
        var unsafeManifest=JsonNode.Parse(original)!;unsafeManifest["Files"]=new JsonArray(JsonValue.Create("MailDigitalEmployee.App.exe"),JsonValue.Create("installed-files.json"),JsonValue.Create("Uninstall.ps1"),JsonValue.Create(@"..\keep.txt"));
        File.WriteAllText(manifestPath,unsafeManifest.ToJsonString());VerifyUninstaller(custom,false);File.WriteAllText(manifestPath,original);
        var moved=Path.Combine(folder,"移动的卸载脚本");Directory.CreateDirectory(moved);File.Copy(Path.Combine(custom,"Uninstall.ps1"),Path.Combine(moved,"Uninstall.ps1"));File.WriteAllText(Path.Combine(moved,"installed-files.json"),original);VerifyUninstaller(moved,false);
        var legacy=Path.Combine(folder,"旧版安装");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy,"MailDigitalEmployee.App.exe"),"fixture");
        File.WriteAllText(Path.Combine(legacy,"Uninstall.ps1"),"throw 'old unsafe uninstaller'");
        File.WriteAllText(Path.Combine(legacy,"installed-files.json"),JsonSerializer.Serialize(new
        {
            Product=DistributionEdition.ProductId, InstallDirectory=legacy, Files=new[]{"MailDigitalEmployee.App.exe","Uninstall.ps1","installed-files.json"}
        }));
        Check(Program.RetireOldUninstaller(legacy,custom),"旧卸载入口未保护。");
        VerifyUninstaller(legacy,true);
        var shortcutFolder=Path.Combine(folder,"模拟快捷方式");Directory.CreateDirectory(shortcutFolder);createShortcut(shortcutFolder,custom);
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;object? linkObject=null;
        try{dynamic link=shell.CreateShortcut(Path.Combine(shortcutFolder,Program.ShortcutName+".lnk"));linkObject=link;Check(InstallerPaths.Same((string)link.TargetPath,Path.Combine(custom,"MailDigitalEmployee.App.exe"))&&InstallerPaths.Same((string)link.WorkingDirectory,custom),"快捷方式仍指向默认位置。");}
        finally{if(linkObject is not null)System.Runtime.InteropServices.Marshal.FinalReleaseComObject(linkObject);System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);}
        var assembly = System.Reflection.Assembly.LoadFile(Path.Combine(custom, "MailDigitalEmployee.App.dll"));
        var demo = (bool)assembly.GetType("MailDigitalEmployee.DistributionEdition")!.GetProperty("IsDemo")!.GetValue(null)!;
        Check(demo == DistributionEdition.IsDemo, "安装包与主程序的演示版标识不一致。");
        var version=FileVersionInfo.GetVersionInfo(Path.Combine(custom,"MailDigitalEmployee.App.exe")).ProductVersion;
        File.WriteAllText(Path.Combine(folder,"verification-result.txt"),$"PASS: app {version}; D drive auto-folder; parent auto-folder; existing installation reuse; no duplicate nesting; exact typed folder; custom Unicode/space path; previous path; root/data/relative/nonempty-folder rejection; payload extracted twice; existing files preserved; managed-file manifest; uninstall dry-run and path-escape/moved-script rejection; custom shortcut target. No installation registry or real user data changed.");
    }
    private static void VerifyUninstaller(string directory,bool expectedSuccess)
    {
        var start=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",Path.Combine(directory,"Uninstall.ps1"),"-VerifyOnly"})start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        if(!process.WaitForExit(30000)){process.Kill(true);throw new Exception("卸载只读校验超时。");}
        Task.WaitAll(stdout,stderr);Check((process.ExitCode==0)==expectedSuccess,"卸载安全校验不符合预期："+stdout.Result+stderr.Result);
    }
}
