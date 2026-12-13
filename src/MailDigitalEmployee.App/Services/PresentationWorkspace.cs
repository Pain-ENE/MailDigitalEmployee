using System.IO;

namespace MailDigitalEmployee.App.Services;

// Pick one root at startup. The password and original backup catalogue always belong to the owner.
internal sealed class PresentationWorkspace(string home)
{
    internal HistoryArchive Original { get; } = new(home);
    internal string TrialRoot { get; } = Path.Combine(home, "Presentation");
    internal HistoryArchive Trial => new(TrialRoot);
    internal string ActiveRoot => Original.Paused ? TrialRoot : home;

    internal void Prepare()
    {
        Original.Recover();
        if (!Original.Paused) return;
        CheckTrial();
        Trial.Recover();
        FinishReset();
    }

    // Keep the reset marker until every old demo credential is gone. A crash must
    // never reconnect the preceding demo account in a newly cleared session.
    private void FinishReset()
    {
        var trial = Trial;
        if (!trial.Paused) return;
        foreach (var file in Directory.EnumerateFiles(TrialRoot).ToArray())
        {
            var leaf = Path.GetFileName(file).ToLowerInvariant();
            if (leaf.EndsWith(".tmp",StringComparison.Ordinal)) leaf = leaf[..^4];
            if (leaf is "settings.json" or "wechat-connection.bin" ||
                (leaf.StartsWith("msal-", StringComparison.Ordinal) && leaf.EndsWith(".bin",StringComparison.Ordinal)))
                File.Delete(file);
        }
        trial.Apply("resume", null);
    }

    private void CheckTrial()
    {
        Directory.CreateDirectory(TrialRoot);
        if (File.GetAttributes(TrialRoot).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("无法使用链接目录作为演示工作区。");
    }

    // Run after exiting the original instance and verifying the owner's password.
    internal void Apply(string action, string? name)
    {
        Prepare();
        if (action == "clear")
        {
            CheckTrial();
            var trial = Trial;
            trial.Recover();
            if (Directory.EnumerateFiles(TrialRoot).Any())
            {
                trial.Apply("clear", null);
                FinishReset();
            }
            if (!Original.Paused) Original.Apply("clear",null);
            return;
        }
        if (action == "trial-restore")
        {
            if (!Original.Paused) throw new InvalidOperationException();
            Trial.Apply("restore", name);
            return;
        }
        if (action is not ("restore" or "resume")) throw new InvalidOperationException();
        if (Original.Paused && Directory.EnumerateFiles(TrialRoot).Any()) Trial.Backup();
        Original.Apply(action, name);
    }
}
