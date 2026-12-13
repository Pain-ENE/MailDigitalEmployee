namespace MailDigitalEmployee.App.Services;

public sealed record TokenTrendDay(DateOnly Date, long Tokens);

public static class TokenAnalyticsService
{
    public static IReadOnlyList<TokenUsageEntry> InRange(IEnumerable<TokenUsageEntry> entries, DateOnly today, int days)
    {
        if (days is not (7 or 30)) throw new ArgumentOutOfRangeException(nameof(days));
        var first = today.AddDays(1 - days);
        return entries.Where(x => TokenUsageStore.WorkDate(x.StartedAt) >= first && TokenUsageStore.WorkDate(x.StartedAt) <= today).ToList();
    }
    public static IReadOnlyList<TokenTrendDay> Trend(IEnumerable<TokenUsageEntry> entries, DateOnly today, int days)
    {
        var totals = InRange(entries, today, days).GroupBy(x => TokenUsageStore.WorkDate(x.StartedAt)).ToDictionary(x => x.Key, x => x.Sum(v => v.TotalTokens));
        return Enumerable.Range(0, days).Select(i => today.AddDays(i + 1 - days)).Select(day => new TokenTrendDay(day, totals.GetValueOrDefault(day))).ToList();
    }
}
