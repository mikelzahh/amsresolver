using System.Globalization;

namespace AMSResolver.Service;

internal readonly record struct JournalPeriod(DateTime? Start, DateTime? End, int? Days)
{
    internal DateTime? StartAt(DateTime sqlNow) => Days is int count ? sqlNow.AddDays(-count) : Start;

    // Calendar end is exclusive. A rolling interval includes the poll instant.
    internal DateTime? EndAt(DateTime sqlNow) => Days.HasValue ? sqlNow.AddTicks(1) : End;

    internal static bool TryCreate(string? month, int? days, string? from, string? to, out JournalPeriod period)
    {
        period = default;
        if (!EndpointHelpers.TryParseMonth(month, out var start, out var end) ||
            days is < 1 or > 365 || (days.HasValue && start.HasValue)) return false;

        if (from != null || to != null)
        {
            if (start.HasValue || days.HasValue ||
                !DateTime.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
                !DateTime.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) ||
                first > last || last == DateTime.MaxValue.Date) return false;
            start = first;
            end = last.AddDays(1);
        }

        period = new(start, end, days);
        return true;
    }
}
