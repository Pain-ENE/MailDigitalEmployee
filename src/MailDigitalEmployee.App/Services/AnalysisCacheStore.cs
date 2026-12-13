using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class CachedAnalysis
{
    public IntentResult? Result { get; set; }
    public bool Failed { get; set; }
}

public sealed class AnalysisCacheStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    private static readonly byte[] Entropy = "MailDigitalEmployee.Analysis.v1"u8.ToArray();
    public AnalysisCacheStore(string? directory = null) => _path = Path.Combine(directory ?? WorkspaceProfile.Directory, "analysis-cache.bin");
    public async Task<CachedAnalysis?> GetAsync(string key)
    {
        await _gate.WaitAsync();
        try { return (await ReadCoreAsync()).GetValueOrDefault(key); }
        finally { _gate.Release(); }
    }
    public async Task PutAsync(string key, IntentResult? result, bool failed)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            entries[key] = new() { Result = result, Failed = failed };
            await SaveCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }
    public async Task<int> AllowFailedRetryAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            var keys = entries.Where(x => x.Value.Failed).Select(x => x.Key).ToList();
            foreach (var key in keys) entries.Remove(key);
            await SaveCoreAsync(entries);
            return keys.Count;
        }
        finally { _gate.Release(); }
    }
    public async Task RemoveAsync(string key)
    {
        await _gate.WaitAsync();
        try { var entries = await ReadCoreAsync(); entries.Remove(key); await SaveCoreAsync(entries); }
        finally { _gate.Release(); }
    }
    private async Task<Dictionary<string, CachedAnalysis>> ReadCoreAsync()
    {
        if (!File.Exists(_path)) return [];
        var bytes = ProtectedData.Unprotect(await File.ReadAllBytesAsync(_path), Entropy, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Dictionary<string, CachedAnalysis>>(bytes) ?? throw new InvalidDataException("分析缓存损坏，已停止自动调用。");
    }
    private async Task SaveCoreAsync(Dictionary<string, CachedAnalysis> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(entries), Entropy, DataProtectionScope.CurrentUser);
        await File.WriteAllBytesAsync(_path + ".tmp", bytes);
        File.Move(_path + ".tmp", _path, true);
    }
}
