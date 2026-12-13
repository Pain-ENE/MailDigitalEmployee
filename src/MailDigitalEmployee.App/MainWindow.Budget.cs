using System.Windows.Media;
using MailDigitalEmployee.App.Models;
using MailDigitalEmployee.App.Services;

namespace MailDigitalEmployee.App;

public partial class MainWindow
{
    private readonly BudgetRefreshQueue _budgetRefreshQueue = new();
    private bool _savingTokenBudget;

    private async Task SaveTokenBudgetAsync(TokenBudgetSettings budget)
    {
        if (_savingTokenBudget) return;
        _savingTokenBudget = true; Dashboard.SetBudgetSaving(true);
        try
        {
            var previous = _settings.TokenBudget;
            var increased = previous.Enabled && (!budget.Enabled || budget.DailyLimit > previous.DailyLimit);
            var tightened = budget.Enabled && (!previous.Enabled || budget.DailyLimit < previous.DailyLimit);
            var updated = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(_settings))!;
            updated.TokenBudget = new() { Enabled = budget.Enabled, DailyLimit = budget.DailyLimit };
            if (!_diagnosticMode) await _settingsStore.SaveAsync(updated);
            // Keep the same live budget object: an already-running batch sees the saved limit too.
            _settings.TokenBudget.Enabled = budget.Enabled;
            _settings.TokenBudget.DailyLimit = budget.DailyLimit;
            if (tightened) _budgetRefreshQueue.CancelPending();
            if (increased)
            {
                _budgetRefreshQueue.Request();
                if (ModelStatusText.Text == "额度暂停")
                {
                    ModelStatusText.Text = "额度已更新";
                    SetConnectionStatusBrush(ModelStatusText, ModelStatusDot, "MutedBrush");
                }
            }
            await Dashboard.RefreshAsync(_settings, _items.ToList(), _diagnosticMode);
            Dashboard.DashboardMessage.Text = _budgetRefreshQueue.HasPending
                ? "额度已保存；正在处理其他任务，结束后会自动重新检查邮件。"
                : "每日额度已保存，立即生效。";
        }
        catch (Exception ex) { Dashboard.DashboardMessage.Text = $"额度保存或刷新未完成：{ex.Message}"; }
        finally { _savingTokenBudget = false; Dashboard.SetBudgetSaving(false); }
        await RunQueuedBudgetRefreshAsync();
    }

    private async Task RunQueuedBudgetRefreshAsync()
    {
        if (_lifetimeCts.IsCancellationRequested) { _budgetRefreshQueue.CancelPending(); return; }
        try
        {
            await _budgetRefreshQueue.RunIfIdleAsync(() => _busy || _refreshInProgress || _savingTokenBudget, async () =>
            {
                if (_diagnosticMode)
                {
                    Dashboard.DashboardMessage.Text = "额度已更新，可用状态已刷新（隔离测试未连接真实服务）。";
                    return;
                }
                if (string.IsNullOrWhiteSpace(_settings.Mail.Username) || string.IsNullOrWhiteSpace(_settings.Mail.Host)
                    || string.IsNullOrWhiteSpace(_settings.Model.BaseUrl) || string.IsNullOrWhiteSpace(_settings.Model.Model))
                {
                    Dashboard.DashboardMessage.Text = "额度已保存；配置邮箱接入和模型接入后，即可刷新分析。";
                    return;
                }
                Dashboard.DashboardMessage.Text = "额度已更新，正在重新检查待处理邮件…";
                // Quota denials never leave a failed-analysis marker. Actual content/HTTP failures
                // and completed analysis remain cached; changing a limit cannot bypass them.
                await RefreshInboxAsync(automatic: false);
                await Dashboard.RefreshAsync(_settings, _items.ToList(), _diagnosticMode, updateForm: false);
                Dashboard.DashboardMessage.Text = "额度更新后的邮件检查已结束，详细结果见“动态”；仍不足时继续按新上限保护。";
            });
        }
        catch (Exception ex) { Dashboard.DashboardMessage.Text = $"额度已保存，重新检查未完成：{ex.Message}。可手动刷新，不会自动重复尝试。"; }
    }
}
