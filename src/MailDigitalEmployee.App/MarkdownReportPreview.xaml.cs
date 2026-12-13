using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MarkdownReportPreview : UserControl
{
    private LocalTodoTask? _report;
    private string? _renderedMarkdown;
    public string Markdown { get; private set; } = "";
    public MarkdownReportPreview() => InitializeComponent();
    public void ShowReport(LocalTodoTask report)
    {
        _report=report;Markdown=MarkdownReportService.AsMarkdown(report);
        PathText.Text=report.ReportFilePath is null?"旧版总结仍保存在应用内，可导出为 .md。":"自动保存："+report.ReportFilePath;
        MessageText.Text=report.ReportFileError;
        FolderButton.IsEnabled=report.ReportFilePath is not null;
        HtmlButton.IsEnabled = !string.IsNullOrEmpty(report.ReportHtmlContent);
        ExportHtmlButton.IsEnabled = HtmlButton.IsEnabled;
        if (!HtmlButton.IsEnabled && string.IsNullOrEmpty(MessageText.Text)) MessageText.Text = "旧报告仍可导出 Markdown。重新生成后可查看 HTML 图文报告。";
        if (_renderedMarkdown != Markdown)
        {
            Preview.Document=BuildPreview(Markdown);
            _renderedMarkdown=Markdown;
        }
    }
    public static FlowDocument BuildPreview(string markdown)
    {
        var document=new FlowDocument{FontFamily=new FontFamily("Segoe UI Variable, Microsoft YaHei UI"),FontSize=13,LineHeight=22,PagePadding=new Thickness(0,0,10,0)};
        document.SetResourceReference(FlowDocument.ForegroundProperty, "InkBrush");
        var lines=markdown.Replace("\r\n","\n").Split('\n');
        foreach(var raw in lines.Take(2000))
        {
            if(string.IsNullOrWhiteSpace(raw)||raw=="---")continue;
            var text=raw;var size=13d;var bold=false;var top=0d;
            if(text.StartsWith("# ")){text=text[2..];size=22;bold=true;}
            else if(text.StartsWith("## ")){text=text[3..];size=15;bold=true;top=16;}
            else if(text.StartsWith("- [x] "))text="✓  "+text[6..];
            else if(text.StartsWith("- [ ] "))text="○  "+text[6..];
            // Text only: no HTML, network images, executable links or browser are used.
            text=Regex.Replace(text.Replace("**",""),@"\\([\\`*_\[\]<>#|])","$1");
            document.Blocks.Add(new Paragraph(new Run(text)){FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,top,0,9)});
        }
        if(lines.Length>2000)document.Blocks.Add(new Paragraph(new Run("预览仅显示前 2000 行。复制或导出可获取完整内容。")));
        return document;
    }
    private void Copy_Click(object sender,RoutedEventArgs e)
    {
        try{if(_report is null)return;Clipboard.SetText(Markdown);MessageText.Text="已复制 Markdown。";}
        catch(Exception ex){MessageText.Text="复制未完成，请稍后重试："+ex.Message;}
    }
    private async void Export_Click(object sender,RoutedEventArgs e)
    {
        if(_report is null)return;
        var report=_report;var markdown=Markdown;
        var dialog=new Microsoft.Win32.SaveFileDialog{Title="导出工作总结",FileName=MarkdownReportService.FileName(report),DefaultExt=".md",Filter="Markdown 文档 (*.md)|*.md",AddExtension=true,OverwritePrompt=true};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        ExportButton.IsEnabled=false;
        try{await MarkdownReportService.ExportCopyAsync(dialog.FileName,markdown,CancellationToken.None);MessageText.Text="已导出："+dialog.FileName;}
        catch(Exception ex){MessageText.Text="导出未完成："+ex.Message;}
        finally{ExportButton.IsEnabled=true;}
    }
    private void Folder_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var folder=_report?.ReportFilePath is string file?Path.GetDirectoryName(file):null;
            if(folder is null||!Directory.Exists(folder)){MessageText.Text="目录暂不可用，请先导出或检查保存位置。";return;}
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});
        }
        catch(Exception ex){MessageText.Text="无法打开目录："+ex.Message;}
    }
    private async void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        if (_report?.ReportHtmlContent is not string html) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "导出 HTML 工作总结", FileName = Path.ChangeExtension(MarkdownReportService.FileName(_report), ".html"), Filter = "HTML 报告 (*.html)|*.html", DefaultExt = ".html", AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        ExportHtmlButton.IsEnabled = false;
        try { await File.WriteAllTextAsync(dialog.FileName, html); MessageText.Text = "已导出 HTML 报告。"; }
        catch (Exception) { MessageText.Text = "导出未完成，请检查目录权限。"; }
        finally { ExportHtmlButton.IsEnabled = true; }
    }
    private async void OpenHtml_Click(object sender, RoutedEventArgs e)
    {
        if (_report?.ReportHtmlContent is not string html) return;
        HtmlButton.IsEnabled = false;
        try
        {
            // Open only the encrypted in-app snapshot, not an externally replaced file.
            var folder = Path.Combine(Path.GetTempPath(), "MailDigitalEmployee-ReportPreview");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, MailSafetyPolicy.Reference(_report.Id) + ".html");
            await File.WriteAllTextAsync(file, html);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
            MessageText.Text = "已打开本机报告副本。临时预览文件同样是明文。";
        }
        catch (Exception) { MessageText.Text = "无法打开浏览器，请使用导出 HTML 后查看。"; }
        finally { HtmlButton.IsEnabled = true; }
    }
}
