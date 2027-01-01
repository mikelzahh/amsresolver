using System.Globalization;

namespace AMSResolver.Service;

// Keep membership at poll time. Detail queries fetch at most one page of bodies.
public sealed record JournalPage(decimal[] Ids, int Total, string? NextBefore);

public static class Journal
{
    public static ChannelMetrics Project(ChannelMetrics ch, IReadOnlyDictionary<string, ResolvedErrorRecord> manual)
    {
        IReadOnlyList<ActiveErrorRef> Open(string kind, IReadOnlyList<ActiveErrorRef> rows) =>
            manual.Count == 0 ? rows : rows.Where(r => !manual.ContainsKey(ResolvedErrorsStore.MakeKey(kind, r.Id))).ToArray();

        var packages = Open("package", ch.ActivePackageErrorRefs);
        var intake = Open("wearego", ch.ActiveIntakeErrorRefs);
        var recentPackages = packages.Count(r => r.InAttentionWindow);
        var recentIntake = intake.Count(r => r.InAttentionWindow);
        var monthIntake = intake.Count(r => r.InMonth);
        var health = ChannelHealth.Evaluate(ch.InCatalog, ch.HasFilter, ch.IsDisabled, ch.ConfigurationConflict,
            recentPackages, recentIntake, ch.Packages, ch.PendingPackages);
        if (health.Status == ChannelHealth.Ok && ch.LastCompletedAt is null)
            health = (ChannelHealth.Unknown, "Нет успешных операций");
        return ch with
        {
            ActivePackageErrorRefs = packages, ActiveIntakeErrorRefs = intake,
            UnresolvedPackageErrors = packages.Count, UnresolvedIntakeErrors = intake.Count,
            DayPackageErrors = packages.Count(r => r.InDay), DayIntakeErrors = intake.Count(r => r.InDay),
            MonthPackageErrors = packages.Count(r => r.InMonth), MonthIntakeErrors = monthIntake,
            RecentPackageErrors = recentPackages, RecentIntakeErrors = recentIntake,
            HealthStatus = health.Status, HealthLabel = health.Label
        };
    }

    public static JournalPage Select(IEnumerable<ChannelMetrics> channels, bool intake, string? channel,
        DateTime? start, DateTime? end, decimal? before)
    {
        var ids = channels.Where(c => string.IsNullOrEmpty(channel) || MonitoringOptions.SameChannel(c.ChannelId, channel))
            .SelectMany(c => intake ? c.ActiveIntakeErrorRefs : c.ActivePackageErrorRefs)
            .Where(r => (!start.HasValue || r.Created >= start) && (!end.HasValue || r.Created < end))
            .Select(r => decimal.Parse(r.Id, CultureInfo.InvariantCulture)).ToArray();
        var page = ids.Where(id => before is null || id < before).OrderDescending().Take(41).ToArray();
        return new(page.Take(40).ToArray(), ids.Length, page.Length > 40 ? page[39].ToString(CultureInfo.InvariantCulture) : null);
    }
}
