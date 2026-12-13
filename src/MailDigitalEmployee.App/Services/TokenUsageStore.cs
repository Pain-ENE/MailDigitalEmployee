using System.IO;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class TokenBudgetExceededException(string message) : InvalidOperationException(message);

public sealed class TokenUsageEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset StartedAt { get; set; }
    public string Purpose { get; set; } = "";
    public string Model { get; set; } = "";
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long TotalTokens { get; set; }
    public bool Estimated { get; set; } = true;
    public string Status { get; set; } = "处理中或上次中断";
    public string MailReference { get; set; } = "";
    public string FinishReason { get; set; } = "";
    public string FailureCode { get; set; } = "";
    public int OutputLimit { get; set; }
    public int ResponseCharacters { get; set; }
    public long? ReasoningTokens { get; set; }
}

public sealed class TokenUsageStore
{
    public static TokenUsageStore Shared { get; } = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    public TokenUsageStore(string? directory = null) => _path = Path.Combine(directory ?? WorkspaceProfile.Directory, "token-usage.json");
    public static DateOnly WorkDate(DateTimeOffset time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, WorkSummaryService.WorkTimeZone).DateTime);

    public async Task<TokenUsageEntry> ReserveAsync(string purpose, string model, long inputEstimate, int maxOutput,
        TokenBudgetSettings budget, CancellationToken ct, DateTimeOffset? time = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var entries = await ReadCoreAsync();
            var now = time ?? DateTimeOffset.UtcNow;
            var required = checked(inputEstimate + maxOutput);
            var used = entries.Where(x => WorkDate(x.StartedAt) == WorkDate(now)).Sum(x => x.TotalTokens);
            if (budget.Enabled && (budget.DailyLimit <= 0 || used > budget.DailyLimit - required))
                throw new TokenBudgetExceededException($"今日 Token 额度不足，模型调用已暂停（已用或预留 {used:N0}，单次保守预留 {required:N0}，上限 {budget.DailyLimit:N0}）。可调高限额，或等待北京时间次日恢复。");
            var entry = new TokenUsageEntry { StartedAt = now, Purpose = purpose, Model = model,
                InputTokens = inputEstimate, OutputTokens = maxOutput, TotalTokens = required };
            entries.Add(entry);
            await SaveCoreAsync(entries);
            return entry;
        }
        finally { _gate.Release(); }
    }

    public async Task CompleteAsync(string id, long? input, long? output, long? total, string status)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            var entry = entries.Single(x => x.Id == id);
            if (input >= 0 && output >= 0 && total >= 0)
            {
                entry.InputTokens = input.Value; entry.OutputTokens = output.Value;
                entry.TotalTokens = Math.Max(total.Value, input.Value + output.Value); entry.Estimated = false;
            }
            entry.Status = status;
            await SaveCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<TokenUsageEntry>> ReadAsync()
    {
        await _gate.WaitAsync();
        try { return await ReadCoreAsync(); }
        finally { _gate.Release(); }
    }
    public async Task AnnotateAsync(string id, string? mailReference = null, string? finishReason = null,
        string? failureCode = null, int? outputLimit = null, int? responseCharacters = null, long? reasoningTokens = null)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            var entry = entries.Single(x => x.Id == id);
            if (mailReference is not null) entry.MailReference = mailReference;
            if (finishReason is not null) entry.FinishReason = finishReason;
            if (failureCode is not null) entry.FailureCode = failureCode;
            if (outputLimit is not null) entry.OutputLimit = outputLimit.Value;
            if (responseCharacters is not null) entry.ResponseCharacters = responseCharacters.Value;
            if (reasoningTokens is not null) entry.ReasoningTokens = reasoningTokens;
            await SaveCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }
    private async Task<List<TokenUsageEntry>> ReadCoreAsync()
        => File.Exists(_path) ? JsonSerializer.Deserialize<List<TokenUsageEntry>>(await File.ReadAllTextAsync(_path))
            ?? throw new InvalidDataException("Token 用量记录损坏，已停止模型调用。") : [];
    private async Task SaveCoreAsync(List<TokenUsageEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        await File.WriteAllTextAsync(_path + ".tmp", JsonSerializer.Serialize(entries));
        File.Move(_path + ".tmp", _path, true);
    }
}
