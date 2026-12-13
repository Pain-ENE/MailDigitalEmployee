using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private readonly HistoryArchive _archive;
    private readonly bool _inPresentation;
    private readonly HistoryArchive _trialArchive;
    private HistoryArchive CurrentHistory => _inPresentation ? _trialArchive : _archive;
    private bool _backingUp;

    private sealed record BackupOption(string Name, bool Trial)
    {
        public override string ToString() => $"{(Trial ? "演示" : "原工作区")}   {Name[..4]}-{Name[4..6]}-{Name[6..8]}  {Name[9..11]}:{Name[11..13]}:{Name[13..15]}  ·  {Name[16..24]}";
    }

    private void UpdateHistoryPage()
    {
        DataModeText.Text = _inPresentation ? "演示工作区 · 原账号已暂停。新配置的账号会真实收发数据。" : "按已保存的接入设置运行";
        ResumeAccessButton.Visibility = _inPresentation ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var names = _archive.List().Select(n => new BackupOption(n,false))
                .Concat(_inPresentation ? _trialArchive.List().Select(n => new BackupOption(n,true)) : []).ToArray();
            HistoryChoices.ItemsSource = names;
            HistoryChoices.SelectedIndex = names.Length > 0 ? 0 : -1;
            RestoreHistoryButton.IsEnabled = names.Length > 0;
            HistoryResult.Text = names.Length == 0 ? "暂无备份" : $"共 {names.Length} 份备份 · 按工作区分组";
        }
        catch { HistoryResult.Text = "备份目录不可读"; RestoreHistoryButton.IsEnabled = false; }
    }

    private bool CanManageHistory()
    {
        if (_workspaceLocked) return false;
        if (_backingUp || _refreshInProgress || _busy || _todoStatusSyncInProgress || _summaryInProgress || _weChatBusy || _weChatBinding != null)
        { HistoryResult.Text = "后台正在处理，请稍后再试。"; return false; }
        if (TaskCenter.Dirty) { HistoryResult.Text = "请先保存待办草稿。"; return false; }
        return true;
    }

    private async void BackupHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!CanManageHistory()) return;
        _backingUp = true;
        HistoryResult.Text = "正在加密并验证备份…";
        try
        {
            var name = await Task.Run(CurrentHistory.Backup);
            UpdateHistoryPage();
            HistoryChoices.SelectedItem = new BackupOption(name,_inPresentation);
            HistoryResult.Text = "已备份，完整性校验通过";
        }
        catch { HistoryResult.Text = "备份失败，请检查文件占用、空间及权限。"; }
        finally { _backingUp = false; }
    }

    private void OpenHistoryFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_workspaceLocked || _diagnosticMode) return;
        try
        {
            var selected = HistoryChoices.SelectedItem is BackupOption option ? (option.Trial ? _trialArchive : _archive) : CurrentHistory;
            Directory.CreateDirectory(selected.Folder);
            _ = selected.List();
            Process.Start(new ProcessStartInfo(selected.Folder) { UseShellExecute = true });
        }
        catch { HistoryResult.Text = "无法打开备份目录。"; }
    }

    private void HistoryAction_Click(object sender, RoutedEventArgs e)
    {
        if (_diagnosticMode || sender is not Button { Tag:string action } || !CanManageHistory()) return;
        if (action == "restore" && HistoryChoices.SelectedItem is not BackupOption) return;
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(App).Assembly.Location);
            start.ArgumentList.Add("--history");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            start.ArgumentList.Add(action == "restore" && HistoryChoices.SelectedItem is BackupOption { Trial: true } ? "trial-restore" : action);
            start.ArgumentList.Add(action == "restore" ? ((BackupOption)HistoryChoices.SelectedItem).Name : "-");
            using var next = Process.Start(start) ?? throw new IOException();
            _exitRequested = true;
            Close();
        }
        catch { HistoryResult.Text = "无法重启，未更改数据。"; }
    }
}
