using System.Configuration;
using System.Data;
using System.Windows;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activationWait;

    private async Task<bool> PrepareHistoryAsync(string[] args)
    {
        var archive = new PresentationWorkspace(WorkspaceProfile.NormalDirectory);
        try { await Task.Run(archive.Prepare); }
        catch
        {
            MessageBox.Show("无法安全打开工作区。请检查备份、磁盘空间和文件占用。后台服务未启动。", "邮箱助手");
            return false;
        }
        if (args.Length != 4 || args[0] != "--history") return true;
        var action = args[2];
        if (action is not ("clear" or "restore" or "trial-restore" or "resume")) return true;
        var store = new PromotionPasswordStore();
        if (!store.Exists) return true;
        var dialog = new PromotionAccessWindow(store, false);
        dialog.AccessTitle.Text = action switch { "clear" => "从零开始演示", "trial-restore" => "还原演示记录", "restore" => "还原原工作区", _ => "恢复原账号接入" };
        dialog.Title = "邮箱助手 · 数据管理";
        dialog.AccessExplanation.Text = action switch
        {
            "clear" => "先备份并清空当前历史，再打开空白演示工作区。原账号不会自动接入。再次清空会重置演示配置，云端数据不变。",
            "trial-restore" => "使用选中的演示备份替换演示记录。原账号仍暂停，演示接入配置保持不变。",
            "restore" => $"备份当前记录后，用 {System.IO.Path.GetFileName(args[3])} 替换本机历史，并按原设置恢复同步。真实信息会重新显示。",
            _ => "将按原设置连接邮箱、微软和机器人。旧邮件可能重新分析、消耗 Token 或重复推送。建议优先还原演示前的备份。"
        };
        dialog.ContinueButton.Content = action == "clear" ? "备份并清空" : "确认恢复";
        if (dialog.ShowDialog() != true) return true;
        try
        {
            await Task.Run(() => archive.Apply(action, args[3]));
            MessageBox.Show(action == "clear" ? "已清空。请在设置中配置演示账号，新接入的服务会真实联网。" : action == "trial-restore" ? "已还原演示记录，原账号仍暂停。" :
                "操作成功，即将按已保存的配置恢复后台接入。", "邮箱助手");
        }
        catch
        {
            MessageBox.Show((archive.Original.Interrupted || archive.Trial.Interrupted || archive.Trial.Paused) ? "操作中断，请检查磁盘空间和文件占用。后台服务未启动，重启时将尝试回滚。" :
                "操作未完成，已保留原数据。请检查备份完整性、文件占用及磁盘空间。", "邮箱助手");
            if (archive.Original.Interrupted || archive.Trial.Interrupted || archive.Trial.Paused) return false;
        }
        return true;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 4 && e.Args[0] == "--history" && int.TryParse(e.Args[1], out var pid))
        {
            try
            {
                using var previous = System.Diagnostics.Process.GetProcessById(pid);
                if (!previous.WaitForExit(15000)) { MessageBox.Show("原进程仍在运行，已取消操作。"); Shutdown(); return; }
            }
            catch (ArgumentException) { }
            catch { Shutdown(); return; }
        }
        const string instance = "MailDigitalEmployee";
        _instanceMutex = new Mutex(true, "Local\\" + instance + ".Desktop", out var firstInstance);
        if (!firstInstance)
        {
            try { using var signal = EventWaitHandle.OpenExisting("Local\\" + instance + ".Activate"); signal.Set(); } catch (WaitHandleCannotBeOpenedException) { }
            Shutdown(); return;
        }
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\" + instance + ".Activate");
        _activationWait = ThreadPool.RegisterWaitForSingleObject(_activateEvent, (_,_) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowFromTray()), null, Timeout.Infinite, false);
        if (!await PrepareHistoryAsync(e.Args)) { Shutdown(); return; }
        WorkspaceProfile.SelectWorkspace(new PresentationWorkspace(WorkspaceProfile.NormalDirectory));
        var window = new MainWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instanceMutex?.Dispose();
        _activationWait?.Unregister(null); _activateEvent?.Dispose();
        base.OnExit(e);
    }
}

