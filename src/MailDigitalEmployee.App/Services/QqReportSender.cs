using System.Text;
using System.IO;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public static class QqReportSender
{
    public static async Task SendAsync(QqBotApi api, string owner, QqReportDocument report, QqReportFormat format,
        string? replyId, CancellationToken ct, TimeSpan? spacing = null)
    {
        IReadOnlyList<string>? markdown = null; IReadOnlyList<byte[]>? images = null;
        if (format == QqReportFormat.Markdown) markdown = QqReportDocument.MarkdownParts(report.Markdown);
        else if (format == QqReportFormat.Image) images = await QqReportImageRenderer.RenderAsync(report, ct);
        else if (format != QqReportFormat.MarkdownFile) throw new InvalidOperationException("报告格式无效，请重新选择。");
        var count = markdown?.Count ?? images?.Count ?? 1;
        var baseName = string.Concat(report.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c)).Trim(' ', '.');
        if (baseName.Length == 0) baseName = "工作报告";
        baseName = baseName[..Math.Min(80, baseName.Length)];
        if (replyId is not null && count > 4) throw new InvalidOperationException("报告超过单条查询可回复的4条消息，请在本机选择 Markdown 文件格式后重新查询。");
        var sent = 0;
        try
        {
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (markdown is not null) await api.SendMarkdownAsync(owner, markdown[i], replyId, i + 1, ct);
                else
                {
                    var data = images is not null ? images[i] : new UTF8Encoding(false).GetBytes(report.Markdown);
                    var name = images is not null ? $"{baseName}-{i + 1:D2}.png" : baseName + ".md";
                    var info = await api.UploadLocalAsync(owner, data, images is not null, name, ct);
                    await api.SendMediaAsync(owner, info, replyId, i + 1, ct);
                }
                sent++;
                if (i + 1 < count) await Task.Delay(spacing ?? TimeSpan.FromSeconds(4), ct);
            }
        }
        catch (QqApiException ex) when (sent > 0)
        { throw new QqApiException(ex.Code, false, $"报告已有 {sent}/{count} 条获 QQ 确认，后续未完成；为防重复整份推送，已停止自动重试。错误码 {ex.Code}。"); }
        catch (Exception ex) when (sent > 0 && ex is not OperationCanceledException)
        { throw new QqApiException(0, false, $"报告已有 {sent}/{count} 条获 QQ 确认，后续结果不确定；请先在 QQ 核查，不自动重发整份报告。"); }
    }
}
