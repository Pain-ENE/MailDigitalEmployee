using System.IO;
using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

public sealed class ProcessingStateStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    public ProcessingStateStore(string? folder = null) => _path = Path.Combine(folder ?? WorkspaceProfile.Directory, "processed.json");

    public async Task<bool> WasProcessedAsync(string messageId, TimeSpan lookback)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await LoadAsync();
            return entries.TryGetValue(messageId, out var entry) && entry.ProcessedAt >= DateTimeOffset.Now.Subtract(lookback);
        }
        finally { _gate.Release(); }
    }

    public async Task<ProcessedState?> GetProcessedAsync(string messageId, TimeSpan lookback)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await LoadAsync();
            if (!entries.TryGetValue(messageId, out var entry) || entry.ProcessedAt < DateTimeOffset.Now.Subtract(lookback)) return null;
            return new ProcessedState(entry.ProcessedAt, entry.TodoTaskId);
        }
        finally { _gate.Release(); }
    }

    public async Task MarkProcessedAsync(string messageId, string? todoTaskId)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await LoadAsync();
            entries[messageId] = new ProcessedEntry(DateTimeOffset.Now, todoTaskId);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllTextAsync(_path + ".tmp", JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    private async Task<Dictionary<string, ProcessedEntry>> LoadAsync() => File.Exists(_path)
        ? JsonSerializer.Deserialize<Dictionary<string, ProcessedEntry>>(await File.ReadAllTextAsync(_path)) ?? []
        : [];

    private sealed record ProcessedEntry(DateTimeOffset ProcessedAt, string? TodoTaskId);
}

public sealed record ProcessedState(DateTimeOffset ProcessedAt, string? TodoTaskId);
