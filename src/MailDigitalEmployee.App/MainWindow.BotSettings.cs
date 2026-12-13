using System.Windows;
using System.Windows.Controls;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private readonly QqNotificationStore _weChatRecordStore;
    private string _botSettingsTab = "QqSettings";
    private bool _refreshingBotRecords;
    private IReadOnlyList<BotRecordRow> _botRecordRows = [];

    private void BotTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name }) SelectBotSettingsTab(name);
    }

    private void SelectBotSettingsTab(string? requested = null)
    {
        if (requested is not null) _botSettingsTab = requested;
        foreach (var pane in new FrameworkElement[] { QqSettings, QuantumSettings, WeChatSettings, BotRecordsSettings })
            pane.Visibility = pane.Name == _botSettingsTab ? Visibility.Visible : Visibility.Collapsed;
        foreach (var tab in BotTabBar.Children.OfType<Button>()) SetNavigationState(tab, (string)tab.Tag == _botSettingsTab);
        if (_botSettingsTab == "BotRecordsSettings") _ = RefreshBotRecordsAsync();
    }

    private async void RefreshBotRecords_Click(object sender, RoutedEventArgs e) => await RefreshBotRecordsAsync();

    private void BotRecordFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BotRecordList is not null) ShowBotRecords();
    }

    private async Task RefreshBotRecordsAsync()
    {
        if (_refreshingBotRecords) return;
        _refreshingBotRecords = true;
        try
        {
            var ct = _lifetimeCts.Token;
            var channels = await Task.WhenAll(Read("QQ", _qqStore), Read("量子密信", _quantumStore), Read("微信", _weChatRecordStore));
            _botRecordRows = channels.SelectMany(channel => channel.Rows).OrderByDescending(row => row.At).ToArray();
            var unavailable = channels.Where(channel => !channel.Available).Select(channel => channel.Name).ToArray();
            BotRecordStatus.Text = unavailable.Length == 0 ? "最近 100 条 · 北京时间 · 不显示消息内容"
                : $"{string.Join("、", unavailable)}记录暂不可读 · 仍可查看其余渠道";
            ShowBotRecords();

            async Task<(string Name, bool Available, IEnumerable<BotRecordRow> Rows)> Read(string label, QqNotificationStore store)
            {
                try { return (label, true, (await store.ReadAsync(ct)).OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new BotRecordRow(label, x.CreatedAt, x.Kind, x.State))); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { return (label, false, []); }
            }
        }
        catch (OperationCanceledException) { }
        finally { _refreshingBotRecords = false; }
    }

    private void ShowBotRecords()
    {
        var filter = (BotRecordFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        var rows = _botRecordRows.Where(x => string.IsNullOrEmpty(filter) || x.Channel == filter).Take(100).ToArray();
        BotRecordList.ItemsSource = rows;
        BotRecordEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record BotRecordRow(string Channel, DateTimeOffset At, string KindCode, string StateCode)
    {
        public string Time => TimeZoneInfo.ConvertTime(At, WorkSummaryService.WorkTimeZone).ToString("MM-dd HH:mm");
        public string Kind => KindCode switch
        {
            "report" => "工作总结", "security" => "安全通知", "test" => "测试通知", "聊天待办回复" => "私聊待办", "查询回复" => "查询结果", _ => "通知"
        };
        public string State => StateCode switch
        {
            "Sent" => "平台已接收", "Pending" => "待发送", "Failed" => "发送失败", "Uncertain" => "送达待确认", "Expired" => "已过期", "Suppressed" => "已取消", _ => "待检查"
        };
    }
}
