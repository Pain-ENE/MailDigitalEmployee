using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed record ReportFileResult(string Path, string Hash, bool PreservedEditedFile);
public sealed record ReportGenerationResult(int Generated, int Exported, IReadOnlyList<string> Warnings);

// This service deliberately has no Graph, authentication or model dependency.
public sealed class MarkdownReportService(LocalTodoStore store, string? defaultDirectory = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public string DefaultDirectory { get; } = defaultDirectory ?? Path.Combine(WorkspaceProfile.Directory, "Reports");
    public string ResolveDirectory(string? configured) => Path.GetFullPath(WorkspaceProfile.IsDemonstration || string.IsNullOrWhiteSpace(configured) ? DefaultDirectory : configured.Trim());
    public async Task<ReportGenerationResult> GenerateAsync(WorkSummarySettings settings, DateTime now, bool force, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var periods = WorkSummaryService.GetReports(settings, now, force);
            var all = await store.ReadAsync();
            var tasks = all.Where(x => x.DeletedAt is null && x.ReportKey is null).OrderBy(x => x.Id, StringComparer.Ordinal)
                .Select(x => new DailyWorkTask(x.Id, x.Title, x.IsCompleted, x.CompletedAt, x.DueDate is null ? null : new DateTimeOffset(DateTime.SpecifyKind(x.DueDate.Value, DateTimeKind.Unspecified), WorkSummaryService.WorkTimeZone.GetUtcOffset(x.DueDate.Value)))).ToList();
            var generated = 0; var exported = 0; var warnings = new List<string>();
            foreach (var period in periods)
            {
                ct.ThrowIfCancellationRequested();
                var fingerprint = Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { format = 2, day = DateOnly.FromDateTime(now), settings.OutputDirectory, tasks })));
                var previous = all.FirstOrDefault(x => x.ReportKey == period.Key);
                if (previous?.DeletedAt is not null || !force && previous?.ReportFingerprint == fingerprint) continue;
                var markdown = WorkSummaryService.BuildMarkdown(period, tasks, now);
                var html = HtmlWorkReport.Build(period, tasks, now);
                LocalTodoTask? report = null;
                // Keep an encrypted, previewable copy even if the external folder is unavailable.
                await store.MutateAsync(local =>
                {
                    report = local.FirstOrDefault(x => x.ReportKey == period.Key);
                    if (report is null) { report = new() { IsTest=WorkspaceProfile.IsDemonstration, ReportKey = period.Key }; local.Add(report); }
                    report.Title = period.Title; report.Notes = markdown; report.ReportFingerprint = fingerprint;
                    report.ReportHtmlContent = html;
                    report.CloudEnabled = false; report.NeedsPush = false; report.ReportFileError = ""; report.UpdatedAt = DateTimeOffset.UtcNow;
                });
                generated++;
                try
                {
                    var file = await WriteManagedAsync(report!, ResolveDirectory(settings.OutputDirectory), markdown, ct);
                    await store.MutateAsync(local =>
                    {
                        var saved = local.Single(x => x.Id == report!.Id);
                        saved.ReportFilePath = file.Path; saved.ReportFileHash = file.Hash;
                    });
                    var htmlFile = await WriteHtmlManagedAsync(report!, ResolveDirectory(settings.OutputDirectory), html, ct);
                    await store.MutateAsync(local =>
                    {
                        var saved = local.Single(x => x.Id == report!.Id);
                        saved.ReportHtmlPath = htmlFile.Path; saved.ReportHtmlHash = htmlFile.Hash;
                    });
                    exported++;
                    if (file.PreservedEditedFile || htmlFile.PreservedEditedFile) warnings.Add($"{period.Name}：原文件已有手动修改，已保留并另存自动更新副本。");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    var message = $"{period.Name}已保存在应用内，HTML／Markdown 写入未全部完成。请检查目录权限或占用后手动生成重试：{ex.Message}";
                    warnings.Add(message);
                    await store.MutateAsync(local => local.Single(x => x.Id == report!.Id).ReportFileError = message);
                }
            }
            return new(generated, exported, warnings);
        }
        finally { _gate.Release(); }
    }
    public static string AsMarkdown(LocalTodoTask report) => report.Notes.TrimStart().StartsWith("# ", StringComparison.Ordinal) ? report.Notes : "# " + WorkSummaryService.MarkdownText(report.Title) + "\n\n" + report.Notes;
    public static string FileName(LocalTodoTask report)
    {
        var safe = string.Concat(report.Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c));
        return (string.IsNullOrWhiteSpace(safe) ? "工作总结" : safe[..Math.Min(safe.Length, 110)]) + ".md";
    }
    public static async Task ExportCopyAsync(string path, string markdown, CancellationToken ct)
    {
        if (!Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("请选择 .md 文件。");
        await File.WriteAllTextAsync(path, markdown, new UTF8Encoding(false), ct);
    }
    public static async Task<ReportFileResult> WriteManagedAsync(LocalTodoTask report, string directory, string markdown, CancellationToken ct)
        => await WriteDocumentManagedAsync(report, directory, markdown, ".md", report.ReportFilePath, report.ReportFileHash, ct);
    public static Task<ReportFileResult> WriteHtmlManagedAsync(LocalTodoTask report, string directory, string html, CancellationToken ct)
        => WriteDocumentManagedAsync(report, directory, html, ".html", report.ReportHtmlPath, report.ReportHtmlHash, ct);
    private static async Task<ReportFileResult> WriteDocumentManagedAsync(LocalTodoTask report, string directory, string markdown, string extension, string? remembered, string? rememberedHash, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var expected = Path.Combine(directory, Path.ChangeExtension(FileName(report), extension));
        // The remembered path may only identify a direct .md child of the selected folder.
        if (remembered is not null && Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(remembered))!).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), StringComparison.OrdinalIgnoreCase)
            && Path.GetExtension(remembered).Equals(extension, StringComparison.OrdinalIgnoreCase)) expected = remembered;
        var bytes = new UTF8Encoding(false).GetBytes(markdown); var hash = Hash(bytes); var preserved = false;
        var basePath = Path.Combine(directory, Path.GetFileNameWithoutExtension(FileName(report)) + "_自动更新");
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(expected))
            {
                // Release the read handle before replacement (Windows may otherwise reject the rename).
                string oldHash;
                await using (var existing = new FileStream(expected, FileMode.Open, FileAccess.Read, FileShare.Read))
                    oldHash = Convert.ToHexString(await SHA256.HashDataAsync(existing, ct));
                if (oldHash == hash) return new(expected, hash, preserved);
                if (!string.Equals(expected, remembered, StringComparison.OrdinalIgnoreCase) || oldHash != rememberedHash)
                { preserved = true; expected = basePath + (attempt == 0 ? "" : "-" + attempt) + extension; continue; }
                var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    await File.WriteAllBytesAsync(temporary, bytes, ct); ct.ThrowIfCancellationRequested();
                    // Recheck after preparing the replacement, preserving an intervening external edit.
                    if(Hash(await File.ReadAllBytesAsync(expected,ct))!=oldHash)
                    {preserved=true;expected=basePath+"-"+(attempt+1)+extension;continue;}
                    File.Move(temporary, expected, true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                return new(expected, hash, preserved);
            }
            try
            {
                // CreateNew prevents taking over an unrelated file that appears between checks.
                var temporary=Path.Combine(directory,"."+Guid.NewGuid().ToString("N")+".tmp");
                try{await File.WriteAllBytesAsync(temporary,bytes,ct);ct.ThrowIfCancellationRequested();File.Move(temporary,expected,false);}
                finally{if(File.Exists(temporary))File.Delete(temporary);}
                return new(expected, hash, preserved);
            }
            catch (IOException) when (File.Exists(expected)) { preserved = true; expected = basePath + "-" + (attempt + 1) + extension; }
        }
        throw new IOException("同名文件过多，请选择其他保存目录。");
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
