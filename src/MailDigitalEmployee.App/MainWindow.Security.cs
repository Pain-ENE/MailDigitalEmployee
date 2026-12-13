using System.IO;
using System.Text.Json;
using System.Windows;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private MailSafetySettings ReadSafetySettings()
    {
        var words = SensitiveKeywordsBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (words.Count > 100 || words.Any(x => x.Length > 256))
            throw new InvalidOperationException("敏感词最多 100 条，每条不超过 256 字；一行一条。");
        return new MailSafetySettings { SensitiveKeywords = words };
    }
    private async Task DemandSafeMailAsync(ActionItem item)
    {
        var mail = new MailMessageSnapshot { MessageId = item.MessageId, Sender = item.Sender, Subject = item.Subject, Body = item.Body, ReceivedAt = item.ReceivedAt };
        var finding = MailSafetyPolicy.Evaluate(mail, _settings.Safety);
        if (finding is null && item.SecurityHoldCode is null) return;
        finding ??= new(item.SecurityHoldCode!, "这封邮件已被风险保护暂停。请在原邮箱人工核查，不支持直接推送。");
        await _securityAudit.RecordAsync(item.MessageId, finding, _lifetimeCts.Token);
        await QueueQqRiskAsync(item.MessageId, finding);
        throw new UnsafeMailException(finding);
    }
    private async Task RefreshSecurityRecordsAsync()
    {
        try
        {
            var records = await _securityAudit.ReadAsync(_lifetimeCts.Token);
            SecurityRecords.ItemsSource = records.OrderByDescending(x => x.FirstSeenAt).Take(100)
                .Select(x => $"{TimeZoneInfo.ConvertTime(x.FirstSeenAt, WorkSummaryService.WorkTimeZone):MM-dd HH:mm}  ·  {x.Code}\n消息指纹 {x.MailReference}  ·  {x.Outcome}").ToList();
            SecurityStatus.Text = records.Count == 0 ? "暂无风险记录。无记录不代表所有邮件都安全。" : $"本机共 {records.Count} 条风险记录，显示最近 100 条。";
        }
        catch (OperationCanceledException) { }
        catch { SecurityStatus.Text = "风险记录无法读取，原文件保持不变。请检查本机数据或权限。"; }
    }
    private async void ExportSecurity_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "mail-security-audit.json", Filter = "脱敏安全记录 (*.json)|*.json", DefaultExt = ".json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var records = await _securityAudit.ReadAsync(_lifetimeCts.Token);
            await File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }), _lifetimeCts.Token);
            SecurityStatus.Text = "已导出脱敏记录，不含原邮件、发件人、主题或密钥。";
        }
        catch (OperationCanceledException) { }
        catch { SecurityStatus.Text = "导出未完成，请检查保存位置。"; }
    }
}
