using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace MailDigitalEmployee.App.Services;

public sealed class PromotionPasswordStore(string? directory = null)
{
    // Retain the original path/entropy so existing unlock passwords work after upgrading.
    private readonly string _path = Path.Combine(directory ?? WorkspaceProfile.NormalDirectory, "promotion-access.bin");
    private static readonly byte[] Entropy = "MailDigitalEmployee.PromotionPassword.v1"u8.ToArray();
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const int Iterations = 210_000;
    private sealed record PasswordRecord(byte[] Salt, byte[] Hash, int Failures = 0, DateTimeOffset? RetryAt = null);
    public bool Exists => File.Exists(_path);

    public async Task CreateAsync(string password)
    {
        if (password.Length < 8 || password.Length > 128) throw new InvalidOperationException("密码需为 8 至 128 个字符。");
        await Gate.WaitAsync();
        try
        {
            if (Exists) throw new InvalidOperationException("解锁密码已设置，请使用已有密码。");
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32));
            await WriteAsync(new(salt, hash), createOnly: true);
        }
        finally { Gate.Release(); }
    }

    public async Task<bool> VerifyAsync(string password)
    {
        await Gate.WaitAsync();
        try
        {
            return await VerifyCoreAsync(password);
        }
        finally { Gate.Release(); }
    }

    public async Task ChangeAsync(string currentPassword, string newPassword)
    {
        if (newPassword.Length < 8 || newPassword.Length > 128) throw new InvalidOperationException("新密码需为 8 至 128 个字符。");
        await Gate.WaitAsync();
        try
        {
            if (!await VerifyCoreAsync(currentPassword)) throw new InvalidOperationException("当前密码不正确。");
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(newPassword, salt, Iterations, HashAlgorithmName.SHA256, 32));
            await WriteAsync(new(salt, hash));
        }
        finally { Gate.Release(); }
    }

    private async Task<bool> VerifyCoreAsync(string password)
    {
        if (!Exists) throw new InvalidOperationException("请先设置解锁密码。");
        var encrypted = await File.ReadAllBytesAsync(_path);
        var data = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        var record = JsonSerializer.Deserialize<PasswordRecord>(data) ?? throw new InvalidDataException("密码记录无法读取。");
        if (record.RetryAt > DateTimeOffset.UtcNow) throw new InvalidOperationException("尝试次数较多，请稍后再试。");
        if (password.Length > 128) return false;
        var hash = await Task.Run(() => Rfc2898DeriveBytes.Pbkdf2(password, record.Salt, Iterations, HashAlgorithmName.SHA256, 32));
        var matched = CryptographicOperations.FixedTimeEquals(hash, record.Hash);
        var failures = matched ? 0 : record.Failures + 1;
        await WriteAsync(record with { Failures = failures, RetryAt = failures >= 5 ? DateTimeOffset.UtcNow.AddSeconds(30) : null });
        return matched;
    }

    private async Task WriteAsync(PasswordRecord record, bool createOnly = false)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(record), Entropy, DataProtectionScope.CurrentUser);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, encrypted);
            File.Move(temporary, _path, overwrite: !createOnly);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
