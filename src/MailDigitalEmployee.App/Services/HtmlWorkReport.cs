using System.Globalization;
using System.Net;
using System.Text;
using MailDigitalEmployee.App.Models;

namespace MailDigitalEmployee.App.Services;

// Self-contained report: no scripts, remote fonts, tracking pixels or network data.
public static class HtmlWorkReport
{
    public static string Build(WorkReportPeriod period, IReadOnlyList<DailyWorkTask> tasks, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        DateOnly Date(DateTimeOffset value) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, WorkSummaryService.WorkTimeZone).DateTime);
        var completed = tasks.Where(t => t.Completed && t.CompletedAt is { } at && TimeZoneInfo.ConvertTime(at, WorkSummaryService.WorkTimeZone).DateTime <= now
            && Date(at) >= period.Start && Date(at) <= period.End).OrderBy(t => t.CompletedAt).ToList();
        var pending = tasks.Where(t => !t.Completed).OrderBy(t => t.DueAt ?? DateTimeOffset.MaxValue).ToList();
        var overdue = pending.Count(t => t.DueAt is { } at && Date(at) < today);
        var dueToday = pending.Count(t => t.DueAt is { } at && Date(at) == today);
        var last = today < period.End ? today : period.End;
        var groups = new List<(string Label, int Count)>();
        // Month buckets for annual reports, daily for a week, seven-day buckets otherwise.
        for (var cursor = period.Start; cursor <= last;)
        {
            var end = period.Type == WorkReportType.Yearly ? cursor.AddMonths(1).AddDays(-1)
                : period.Type == WorkReportType.Weekly ? cursor : cursor.AddDays(6);
            if (end > last) end = last;
            groups.Add((period.Type == WorkReportType.Yearly ? cursor.ToString("M月", CultureInfo.InvariantCulture)
                : cursor == end ? cursor.ToString("MM/dd", CultureInfo.InvariantCulture)
                : $"{cursor:MM/dd}–{end:MM/dd}", completed.Count(t => Date(t.CompletedAt!.Value) >= cursor && Date(t.CompletedAt.Value) <= end)));
            cursor = end.AddDays(1);
        }
        var max = Math.Max(1, groups.Select(g => g.Count).DefaultIfEmpty().Max());
        var bars = string.Join("", groups.Select(g => $"<div class=bar-row><span>{E(g.Label)}</span><div class=track><div class=bar style=\"width:{(100d * g.Count / max).ToString("0.##", CultureInfo.InvariantCulture)}%\"></div></div><strong>{g.Count}</strong></div>"));
        string List(IEnumerable<DailyWorkTask> list, bool done)
        {
            var rows = list.Select(t => "<li><span class=task-title>" + E(t.Title) + "</span><span class=task-meta>" +
                (done ? "已完成 · " + Date(t.CompletedAt!.Value).ToString("MM/dd") : t.DueAt is { } due ? (Date(due) < today ? "已逾期 · " : "截止 · ") + Date(due).ToString("yyyy-MM-dd") : "未设置日期") + "</span></li>");
            return rows.Any() ? "<ul>" + string.Concat(rows) + "</ul>" : "<p class=muted>暂无记录</p>";
        }
        return $$"""
        <!doctype html><html lang="zh-CN"><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src 'none'; base-uri 'none'; form-action 'none'">
        <meta name="viewport" content="width=device-width,initial-scale=1"><title>{{E(WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestTitle(period.Title) : period.Title)}} · 邮箱助手</title>
        <style>
        :root{color-scheme:light;--ink:#203532;--muted:#687b77;--mint:#83c5b6;--line:#e1eae7}
        *{box-sizing:border-box}body{margin:0;background:#f4f7f6;color:var(--ink);font:15px/1.7 "Segoe UI Variable","Microsoft YaHei UI",sans-serif}
        main{max-width:1080px;margin:0 auto;padding:56px 32px}header{margin-bottom:32px}.brand{display:flex;align-items:center;gap:10px;font-size:13px;font-weight:600;color:var(--muted)}
        .logo{display:grid;place-items:center;width:32px;height:32px;border-radius:10px;background:var(--mint);color:#183c32;font-size:19px}h1{font-size:clamp(26px,4vw,40px);line-height:1.3;letter-spacing:-1px;margin:24px 0 12px}h2{font-size:18px;margin:0 0 8px}.muted,footer{color:var(--muted);font-size:13px}
        .cards{display:grid;grid-template-columns:repeat(4,1fr);gap:14px;margin:28px 0}.card,section{background:white;border:1px solid var(--line);border-radius:20px;padding:24px}.card p{margin:0;color:var(--muted);font-size:13px}.number{display:block;font-size:36px;line-height:1.5;font-weight:650;font-variant-numeric:tabular-nums}.warn{color:#966221}
        section{margin:18px 0}.bar-row{display:grid;grid-template-columns:120px 1fr 40px;align-items:center;gap:14px;margin:14px 0;font-size:12px}.track{height:14px;background:#edf4f1;border-radius:8px;overflow:hidden}.bar{height:100%;background:var(--mint);border-radius:8px}.bar-row strong{text-align:right}
        ul{list-style:none;margin:18px 0 0;padding:0}li{padding:14px 0;border-top:1px solid var(--line);display:flex;gap:20px;justify-content:space-between}.task-title{overflow-wrap:anywhere;white-space:pre-wrap}.task-meta{color:var(--muted);font-size:12px;flex-shrink:0}footer{margin-top:32px}.note{padding:16px 20px;border-radius:14px;background:#e8f2ee;font-size:13px}
        @media(max-width:650px){main{padding:28px 18px}.cards{grid-template-columns:repeat(2,1fr)}.card,section{padding:18px}li{flex-direction:column;gap:3px}.bar-row{grid-template-columns:95px 1fr 28px;gap:8px} }
        @media print{body{background:white}main{padding:0}.cards{break-inside:avoid}section{break-inside:auto}.bar{print-color-adjust:exact} }
        </style></head><body><main>
        <header><div class=brand><span class=logo aria-hidden=true>✉</span> 邮箱助手 · 工作回顾</div><h1>{{E(WorkspaceProfile.IsDemonstration ? WorkspaceProfile.TestTitle(period.Title) : period.Title)}}</h1>
        <div class=muted>统计周期 {{period.Start:yyyy-MM-dd}} — {{period.End:yyyy-MM-dd}}<br>生成于 {{now:yyyy-MM-dd HH:mm}}（北京时间）</div></header>
        <div class=cards><div class=card><p>本周期完成</p><span class=number>{{completed.Count}}</span></div><div class=card><p>当前待完成</p><span class=number>{{pending.Count}}</span></div><div class=card><p>当前已逾期</p><span class="number warn">{{overdue}}</span></div><div class=card><p>今日截止 · 未完成</p><span class=number>{{dueToday}}</span></div></div>
        <div class=note>{{(overdue > 0 ? $"有 {overdue} 项待办已逾期，建议优先检查下方待完成清单。" : pending.Count == 0 ? "当前没有待完成事项。" : "按截止日期整理待完成事项，未设置日期的任务排在最后。")}}</div>
        <section><h2>完成量趋势</h2><p class=muted>按任务完成时间统计；横条长度表示同一报告内的相对数量，不代表完成率。</p>{{bars}}</section>
        <section><h2>本周期已完成 · {{completed.Count}}</h2>{{List(completed, true)}}</section>
        <section><h2>当前待完成 · {{pending.Count}}</h2><p class=muted>截至生成时的全部未完成事项，包含跨期任务，并非历史期末快照。</p>{{List(pending, false)}}</section>
        <footer>来源：本机待办记录，不代表全部实际工作。未调用模型，不上传微软或机器人。<br>HTML / Markdown 为明文文件，请存放于单位允许的目录。图表仅描述已记录数据，不推断工作绩效。</footer>
        </main></body></html>
        """;
    }
    private static string E(string text) => WebUtility.HtmlEncode(text);
}
