using System.IO;

namespace MailDigitalEmployee.Setup;

internal static class InstallerPaths
{
    public static string ProductFolder => DistributionEdition.ProductId;
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs",ProductFolder);
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MailDigitalEmployee");
    public static bool Same(string a,string b)=>string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);
    private static bool Within(string path,string root)=>Same(path,root)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static string FullLocalPath(string value)
    {
        var input=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')).Replace('/','\\');
        if(!Path.IsPathFullyQualified(input)||input.Length<3||!char.IsAsciiLetter(input[0])||input[1]!=':'||input[2]!='\\')
            throw new InvalidOperationException("请输入本机磁盘的完整路径，例如 D:\\Apps\\MailDigitalEmployee。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
    }
    // The folder picker selects a parent, except when it is already the product/installed folder.
    public static string FromBrowseSelection(string value)
    {
        var full=FullLocalPath(value);
        if(Same(full,Path.GetPathRoot(full)!)||
            (!string.Equals(Path.GetFileName(full),ProductFolder,StringComparison.OrdinalIgnoreCase)&&!File.Exists(Path.Combine(full,"MailDigitalEmployee.App.exe"))))
            full=Path.Combine(full,ProductFolder);
        return Normalize(full);
    }
    // A manually entered custom folder stays exact; a bare drive gets the safe product child.
    public static string FromTypedPath(string value)
    {
        var full=FullLocalPath(value);
        return Normalize(Same(full,Path.GetPathRoot(full)!)?Path.Combine(full,ProductFolder):full);
    }
    public static string Normalize(string value)
    {
        var full=FullLocalPath(value);
        if(Same(full,Path.GetPathRoot(full)!))throw new InvalidOperationException("不能直接安装到磁盘根目录，请选择专用子文件夹。");
        foreach(var part in full[3..].Split('\\'))
            if(part.Length==0||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||part.EndsWith(' ')||part.EndsWith('.'))throw new InvalidOperationException("安装路径包含无效的文件夹名称。");
        if(Within(full,DataDirectory)||Within(DataDirectory,full))throw new InvalidOperationException("安装目录不能与配置和待办数据目录重叠。");
        var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(!string.IsNullOrWhiteSpace(windows)&&Within(full,windows))throw new InvalidOperationException("不能安装到 Windows 系统目录。");
        foreach(var special in new[]{Environment.SpecialFolder.UserProfile,Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.MyMusic,Environment.SpecialFolder.MyPictures,Environment.SpecialFolder.MyVideos,Environment.SpecialFolder.Favorites,Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData})
        {
            var folder=Environment.GetFolderPath(special);
            if(!string.IsNullOrWhiteSpace(folder)&&Same(full,folder))throw new InvalidOperationException("请选择专用子文件夹，不要直接使用个人或系统公共目录。");
        }
        if(Same(full,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads")))throw new InvalidOperationException("请在下载目录内创建专用安装子文件夹。");
        return full;
    }
    public static string InitialDirectory(string? previous)
    {
        try{if(!string.IsNullOrWhiteSpace(previous))return Normalize(previous);}catch(ArgumentException){}catch(InvalidOperationException){}catch(NotSupportedException){}
        return DefaultDirectory;
    }
    public static string ValidateDestination(string value)
    {
        var full=Normalize(value);
        EnsureNoLinks(full);
        if(File.Exists(full))throw new InvalidOperationException("该路径是文件，请选择文件夹。");
        if(Directory.Exists(full)&&Directory.EnumerateFileSystemEntries(full).Any()&&!File.Exists(Path.Combine(full,"MailDigitalEmployee.App.exe")))
            throw new InvalidOperationException("该文件夹已有其他文件，请选择空文件夹或原来的邮箱助手安装目录。");
        var manifestPath = Path.Combine(full, "installed-files.json");
        if (File.Exists(manifestPath))
        {
            using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (manifest.RootElement.GetProperty("Product").GetString() is not ("MailDigitalEmployee" or "MailDigitalEmployee.Demo"))
                throw new InvalidOperationException("请选择邮箱助手原安装目录或空文件夹。");
        }
        return full;
    }
    public static void EnsureNoLinks(string value)
    {
        for(string? current=Path.GetFullPath(value);!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
        {
            try{if(File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("为保证安装和卸载安全，请选择不包含链接的真实文件夹。");}
            catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
}
