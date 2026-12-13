using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MailDigitalEmployee.App.Services;

// Local, deterministic WPF drawing. No browser, scripts, network resources, AI or Apple-only fonts.
public static class QqReportImageRenderer
{
    private static readonly Typeface Font = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private sealed record Row(string Text, bool Heading);
    public static Task<IReadOnlyList<byte[]>> RenderAsync(QqReportDocument report, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<IReadOnlyList<byte[]>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.TrySetResult(Render(report, ct)); }
            catch (OperationCanceledException) { completion.TrySetCanceled(ct); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true, Name = "QQ report image renderer" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task;
    }
    private static IReadOnlyList<byte[]> Render(QqReportDocument report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The chart and metadata already represent the first part of the Markdown.
        var details = report.Markdown.Split('\n').SkipWhile(x => !x.StartsWith("## 本周期已完成") && !x.StartsWith("任务标题共享未开启"))
            .Where(x => !string.IsNullOrWhiteSpace(x) && x != "---")
            .Select(x => new Row(Regex.Replace(x.Replace("**", "").TrimStart('#', ' '), @"\\([\\`*_\[\]<>#|])", "$1"), x.StartsWith("## "))).ToList();
        if (details.Count == 0) details.Add(new("详情请在本机报告查看。", false));
        var pages = new List<List<Row>>(); var cursor = 0;
        while (cursor < details.Count)
        {
            if (pages.Count >= 12) throw new InvalidOperationException("报告图片超过12页，请选择 Markdown 文件格式。");
            var y = pages.Count == 0 ? ChartBottom(report) + 48 : 215d;
            var rows = new List<Row>();
            while (cursor < details.Count)
            {
                var row = details[cursor]; var height = Text(row.Text, row.Heading ? 28 : 23, Brushes.Black, row.Heading).Height + (row.Heading ? 24 : 14);
                if (y + height > 1480) break;
                rows.Add(row); y += height; cursor++;
            }
            if (rows.Count == 0) throw new InvalidOperationException("报告包含无法分页的长段落，请选择 Markdown 文件格式。");
            pages.Add(rows);
        }
        var output = new List<byte[]>();
        for (var page = 0; page < pages.Count; page++)
        {
            ct.ThrowIfCancellationRequested();
            var contentStart = page == 0 ? ChartBottom(report) + 48 : 215d;
            var contentHeight = pages[page].Sum(row => Text(row.Text, row.Heading ? 28 : 23, Brushes.Black, row.Heading).Height + (row.Heading ? 24 : 14));
            var pageHeight = (int)Math.Clamp(Math.Ceiling(contentStart + contentHeight + 120), 740, 1600);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var ink = Brush("#203532"); var muted = Brush("#647872"); var mint = Brush("#83C5B6");
                dc.DrawRectangle(Brush("#F5F8F7"), null, new Rect(0, 0, 1080, pageHeight));
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(32, 32, 1016, pageHeight - 64), 28, 28);
                dc.DrawRoundedRectangle(mint, null, new Rect(64, 64, 42, 42), 12, 12);
                var pen = new Pen(ink, 2);
                dc.DrawRectangle(null, pen, new Rect(74, 77, 22, 15));
                dc.DrawLine(pen, new Point(74, 77), new Point(85, 85)); dc.DrawLine(pen, new Point(96, 77), new Point(85, 85));
                dc.DrawText(Text("邮箱助手 · 工作回顾", 20, muted), new Point(122, 68));
                dc.DrawText(Text(report.Title, 36, ink, true), new Point(64, 120));
                dc.DrawText(Text(report.Period, 20, muted), new Point(64, 178));
                var y = 215d;
                if (page == 0)
                {
                    var labels = new[] { "本周期完成", "当前待完成", "当前逾期" }; var values = new[] { report.Completed, report.Pending, report.Overdue };
                    for (var i = 0; i < 3; i++)
                    {
                        var x = 64 + i * 318;
                        dc.DrawRoundedRectangle(Brush("#EDF5F1"), null, new Rect(x, 228, 296, 130), 18, 18);
                        dc.DrawText(Text(labels[i], 19, muted), new Point(x + 20, 244));
                        dc.DrawText(Text(values[i].ToString(CultureInfo.InvariantCulture), 43, ink, true), new Point(x + 20, 280));
                    }
                    dc.DrawText(Text("完成量趋势", 27, ink, true), new Point(64, 390));
                    var maximum = Math.Max(1, report.Trend.Select(x => x.Count).DefaultIfEmpty().Max());
                    for (var i = 0; i < report.Trend.Count; i++)
                    {
                        var at = 440 + i * 40;
                        dc.DrawText(Text(report.Trend[i].Label, 18, muted), new Point(64, at));
                        dc.DrawRoundedRectangle(Brush("#EDF3F0"), null, new Rect(240, at + 8, 650, 16), 8, 8);
                        var width = 650d * report.Trend[i].Count / maximum;
                        if (width > 0) dc.DrawRoundedRectangle(mint, null, new Rect(240, at + 8, width, 16), 8, 8);
                        dc.DrawText(Text(report.Trend[i].Count.ToString(CultureInfo.InvariantCulture), 18, ink), new Point(920, at));
                    }
                    y = ChartBottom(report) + 48;
                }
                foreach (var row in pages[page])
                {
                    var text = Text(row.Text, row.Heading ? 28 : 23, ink, row.Heading);
                    dc.DrawText(text, new Point(64, y)); y += text.Height + (row.Heading ? 24 : 14);
                }
                dc.DrawText(Text($"截至 {report.GeneratedAt} · 北京时间 · 第 {page + 1}/{pages.Count} 页", 18, muted), new Point(64, pageHeight - 88));
            }
            var bitmap = new RenderTargetBitmap(1080, pageHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream(); encoder.Save(stream);
            if (stream.Length > 4_000_000) throw new InvalidOperationException("报告图片超过安全上传上限，请改用 Markdown 文件。");
            output.Add(stream.ToArray());
        }
        return output;
    }
    private static double ChartBottom(QqReportDocument report) => 440 + Math.Max(1, report.Trend.Count) * 40;
    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
    private static FormattedText Text(string text, double size, System.Windows.Media.Brush brush, bool bold = false)
    {
        var face = bold ? new Typeface(Font.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : Font;
        return new(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight, face, size, brush, 1) { MaxTextWidth = 950, LineHeight = size * 1.45 };
    }
}
