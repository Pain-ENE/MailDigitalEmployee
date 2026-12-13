using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

public static class ReportDeliveryPolicy
{
    public static bool Selected(WorkSummarySettings settings, WorkReportPeriod period, string channel)
        => period.Type != WorkReportType.Weekly || (channel == "qq" ? settings.WeeklyToQq : settings.WeeklyToQuantum);
    public static string QqReadiness(AppSettings settings, bool connected)
        => !settings.Reports.WeeklyToQq ? "未选为周报渠道" : !settings.Qq.Enabled ? "未开启服务" : !settings.Qq.PushReports ? "未允许报告通知"
            : settings.Qq.OwnerOpenId.Length == 0 ? "待绑定本人" : !connected ? "未连接，等待恢复" : "就绪 · 按周期发送";
    public static string QuantumReadiness(AppSettings settings, bool connected)
        => !settings.Reports.WeeklyToQuantum ? "未选为周报渠道" : !settings.Quantum.Enabled ? "未开启服务" : !settings.Quantum.AllowOrdinaryMessages ? "待确认普通消息外发"
            : !settings.Quantum.PushReports ? "未允许报告通知" : settings.Quantum.OwnerId.Length == 0 ? "待绑定本人" : !connected ? "未连接，等待恢复" : "就绪 · 普通消息";
}
