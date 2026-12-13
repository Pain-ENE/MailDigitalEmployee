using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class DashboardView : UserControl
{
    public event EventHandler<TokenBudgetSettings>? BudgetSaved;
    public event EventHandler? RetryRequested;
    public int SelectedDays { get; private set; } = 7;
    private AppSettings _settings = AppSettings.CreateDefault();
    private List<TokenUsageEntry> _entries = [];
    private bool _diagnostic;
    private bool _animateTrend = true;
    public DashboardView() { InitializeComponent(); }
    public void SetBudgetSaving(bool saving) { SaveBudgetButton.IsEnabled = !saving; SaveBudgetButton.Content = saving ? "正在保存…" : "保存额度"; }
    public async Task RefreshAsync(AppSettings settings, IReadOnlyList<ActionItem> items, bool diagnostic = false, bool updateForm = true)
    {
        _settings = settings; _diagnostic = diagnostic;
        try
        {
            _entries = diagnostic ? [] : (await TokenUsageStore.Shared.ReadAsync()).ToList();
            var today = DateOnly.FromDateTime(WorkSummaryService.Now);
            var startWeek = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var month = new DateOnly(today.Year, today.Month, 1);
            var daily = _entries.Where(x => TokenUsageStore.WorkDate(x.StartedAt) == today).ToList();
            var used = daily.Sum(x => x.TotalTokens);
            TodayTokens.Text = used.ToString("N0");
            WeekTokens.Text = _entries.Where(x => TokenUsageStore.WorkDate(x.StartedAt) >= startWeek && TokenUsageStore.WorkDate(x.StartedAt) <= today).Sum(x => x.TotalTokens).ToString("N0");
            MonthTokens.Text = _entries.Where(x => TokenUsageStore.WorkDate(x.StartedAt) >= month && TokenUsageStore.WorkDate(x.StartedAt) <= today).Sum(x => x.TotalTokens).ToString("N0");
            TodayDetail.Text = $"输入 {daily.Sum(x => x.InputTokens):N0} · 输出 {daily.Sum(x => x.OutputTokens):N0}";
            MonthCalls.Text = $"{_entries.Count(x => TokenUsageStore.WorkDate(x.StartedAt) >= month && TokenUsageStore.WorkDate(x.StartedAt) <= today):N0} 次模型请求";
            BudgetStatus.Text = settings.TokenBudget.Enabled ? $"已用或预留 {used:N0} / {settings.TokenBudget.DailyLimit:N0} Token" : $"未开启上限 · 今日 {used:N0} Token";
            BudgetProgress.Value = settings.TokenBudget.DailyLimit > 0 ? Math.Min(100, 100.0 * used / settings.TokenBudget.DailyLimit) : 0;
            if (updateForm) { BudgetEnabled.IsChecked = settings.TokenBudget.Enabled; DailyLimitBox.Text = settings.TokenBudget.DailyLimit.ToString(); }
            RenderRange();
        }
        catch (Exception ex) { DashboardMessage.Text = $"读取用量失败：{ex.Message}"; }
    }
    public void SetRange(int days)
    {
        if (days is not (7 or 30)) throw new ArgumentOutOfRangeException(nameof(days));
        SelectedDays = days; _animateTrend = true; RenderRange();
    }
    private void RenderRange()
    {
        var today = DateOnly.FromDateTime(WorkSummaryService.Now);
        var range = TokenAnalyticsService.InRange(_entries, today, SelectedDays);
        var trend = TokenAnalyticsService.Trend(_entries, today, SelectedDays);
        RangeRequestsLabel.Text = $"近 {SelectedDays} 天请求";
        RangeRequests.Text = range.Count.ToString("N0");
        RangeEstimates.Text = $"{range.Count(x => x.Estimated)} 次估算/预留";
        RangeTotal.Text = $"{range.Sum(x => x.TotalTokens):N0} Token";
        TrendCaption.Text = $"{today.AddDays(1 - SelectedDays):yyyy.MM.dd} — {today:yyyy.MM.dd}";
        CallsCaption.Text = $"近 {SelectedDays} 天 · 最近 100 条请求";
        UsageNotice.Text = _entries.Count == 0 ? "尚无调用记录。用量从新版开始记录，历史消耗不会补算。"
            : $"当前范围含 {range.Count(x => x.Estimated)} 次估算/预留记录；API 返回 usage 时按实际用量结算，以服务商账单为准。";
        foreach (var button in new[] { SevenDaysButton, ThirtyDaysButton })
        {
            var selected = (button == SevenDaysButton) == (SelectedDays == 7);
            if (selected) button.SetResourceReference(Button.BackgroundProperty, "SurfaceBrush");
            else button.Background = Brushes.Transparent;
            button.SetResourceReference(Button.ForegroundProperty, selected ? "AccentBrush" : "MutedBrush");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        TrendBars.Children.Clear(); TrendBars.Columns = SelectedDays;
        var maximum = Math.Max(1, trend.Max(x => x.Tokens));
        for (var i = 0; i < trend.Count; i++)
        {
            var day = trend[i];
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(SelectedDays == 7 ? 5 : 1,0,SelectedDays == 7 ? 5 : 1,0) };
            if (SelectedDays == 7) panel.Children.Add(WithMutedText(new TextBlock { Text = day.Tokens.ToString("N0"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center }));
            var height = Math.Max(2, 120.0 * day.Tokens / maximum);
            var bar = new Border { Height = height, CornerRadius = new CornerRadius(4,4,0,0),
                Margin = new Thickness(SelectedDays == 7 ? 8 : 2,6,SelectedDays == 7 ? 8 : 2,6), ToolTip = $"{day.Date:yyyy-MM-dd}：{day.Tokens:N0} Token" };
            bar.SetResourceReference(Border.BackgroundProperty, i == trend.Count - 1 ? "AccentBrush" : "ChartMutedBrush");
            if (_animateTrend && SystemParameters.ClientAreaAnimation) bar.BeginAnimation(HeightProperty, new DoubleAnimation(0,height,TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            panel.Children.Add(bar);
            if (SelectedDays == 7) panel.Children.Add(WithMutedText(new TextBlock { Text = day.Date.ToString("M/d"), FontSize = 10, Height = 15, TextAlignment = TextAlignment.Center }));
            TrendBars.Children.Add(panel);
        }
        TrendAxis.Children.Clear();
        TrendAxis.Visibility = SelectedDays == 30 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var offset in SelectedDays == 30 ? new[] { 0, 7, 14, 21, 29 } : Array.Empty<int>())
            TrendAxis.Children.Add(WithMutedText(new TextBlock { Text = trend[offset].Date.ToString("M/d"), FontSize = 10, TextAlignment = offset == 0 ? TextAlignment.Left : offset == 29 ? TextAlignment.Right : TextAlignment.Center }));
        _animateTrend = false;
        CallsGrid.ItemsSource = range.OrderByDescending(x => x.StartedAt).Take(100).Select(x => new
        { Time = TimeZoneInfo.ConvertTime(x.StartedAt, WorkSummaryService.WorkTimeZone).ToString("MM-dd HH:mm:ss"), x.Purpose, x.Model,
            Tokens = x.TotalTokens.ToString("N0"), Basis = x.Estimated ? "估算/预留" : "接口实际", x.Status }).ToList();
    }
    private static TextBlock WithMutedText(TextBlock label)
    {
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return label;
    }
    private void SevenDays_Click(object sender, RoutedEventArgs e) => SetRange(7);
    private void ThirtyDays_Click(object sender, RoutedEventArgs e) => SetRange(30);
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(_settings, [], _diagnostic);
    private void SaveBudget_Click(object sender, RoutedEventArgs e)
    {
        if (!long.TryParse(DailyLimitBox.Text, out var limit) || limit <= 0 || limit > 1_000_000_000_000)
        { DashboardMessage.Text = "请输入 1 至 1,000,000,000,000 之间的每日 Token 上限。"; return; }
        BudgetSaved?.Invoke(this, new TokenBudgetSettings { Enabled = BudgetEnabled.IsChecked == true, DailyLimit = limit });
    }
    private void Retry_Click(object sender, RoutedEventArgs e) => RetryRequested?.Invoke(this, EventArgs.Empty);
    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Microsoft.Win32.SaveFileDialog { Title = "导出脱敏调用诊断", FileName = $"邮箱助手-诊断-{WorkSummaryService.Now:yyyyMMdd}.json", Filter = "JSON 诊断文件|*.json" };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            var entries = _diagnostic ? [] : await TokenUsageStore.Shared.ReadAsync();
            await System.IO.File.WriteAllTextAsync(picker.FileName, DiagnosticsExporter.Serialize(entries));
            DashboardMessage.Text = "诊断已导出，不包含邮件正文、主题或登录信息。";
        }
        catch (Exception ex) { DashboardMessage.Text = $"导出未完成：{ex.Message}"; }
    }
}
