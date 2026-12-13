using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public sealed class ActionHistoryStore
{
    private static readonly byte[] Entropy = "MailDigitalEmployee.History.v1"u8.ToArray();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    public ActionHistoryStore(string? folder = null) => _path = Path.Combine(folder ?? WorkspaceProfile.Directory, "history.bin");

    public async Task<IReadOnlyList<ActionItem>> LoadAsync()
    {
        await _gate.WaitAsync();
        try { return await LoadCoreAsync(); }
        finally { _gate.Release(); }
    }

    public async Task UpsertAsync(ActionItem item)
    {
        if (item.IsDemo) return;
        WorkspaceProfile.RequireTest(item.IsTest);
        await _gate.WaitAsync();
        try
        {
            var items = (await LoadCoreAsync()).ToList();
            items.RemoveAll(x => x.MessageId == item.MessageId);
            items.Add(item);
            var json = JsonSerializer.SerializeToUtf8Bytes(items.OrderByDescending(x => x.ReceivedAt).Take(500));
            var encrypted = ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllBytesAsync(_path + ".tmp", encrypted);
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<ActionItem>> LoadCoreAsync()
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var encrypted = await File.ReadAllBytesAsync(_path);
            var json = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            var items = JsonSerializer.Deserialize<List<ActionItem>>(json) ?? [];
            return WorkspaceProfile.IsDemonstration ? items.Where(item => item.IsTest).ToList() : items;
        }
        catch (CryptographicException) { return []; }
        catch (JsonException) { return []; }
    }
}
