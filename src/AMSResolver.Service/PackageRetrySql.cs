namespace AMSResolver.Service;

internal static class PackageRetrySql
{
    private static readonly string[] DefaultMovementChannels = ["216_SPAREPARTLOG_GDP_TOIR"];

    internal static bool RequiresMovementEvidence(string channel, IReadOnlyList<string>? configuredChannels = null)
    {
        var list = configuredChannels ?? DefaultMovementChannels;
        return list.Any(item => !string.IsNullOrWhiteSpace(item) && MonitoringOptions.SameChannel(channel, item));
    }

    // Identifiers come from web schema metadata. The VALUES clause contains generated parameter names.
    internal static string MatchWholePackage(string table, string key, bool local, bool remote, string values)
    {
        static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
        var rows = "web." + Quote(table);
        var column = Quote(key);
        var noRowErrors = (local ? "AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), candidate.LocalException))), N'') IS NULL " : "")
                        + (remote ? "AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), candidate.ErrText))), N'') IS NULL " : "");
        return $"""
            SELECT input.DeliveryID, retry.DeliveryID
            FROM (VALUES {values}) AS input(DeliveryID)
            JOIN web.Delivery AS original ON original.DeliveryID = input.DeliveryID
            CROSS APPLY (
                SELECT TOP (1) completed.DeliveryID
                FROM {rows} AS anchor
                JOIN {rows} AS candidate ON candidate.{column} = anchor.{column}
                JOIN web.Delivery AS completed ON completed.DeliveryID = candidate.DeliveryID
                WHERE anchor.DeliveryID = original.DeliveryID
                  AND completed.DeliveryID > original.DeliveryID
                  AND REPLACE(completed.ChannelID, N'-', N'_') = REPLACE(original.ChannelID, N'-', N'_')
                  AND completed.Completed IS NOT NULL
                  AND completed.Hided IS NULL
                  AND NULLIF(LTRIM(RTRIM(completed.LocalException)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(completed.ErrText)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(completed.ErrConfirm)), N'') IS NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM {rows} AS source
                      WHERE source.DeliveryID = original.DeliveryID
                      GROUP BY source.{column}
                      HAVING source.{column} IS NULL OR COUNT_BIG(*) <> 1
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM {rows} AS source
                      WHERE source.DeliveryID = original.DeliveryID
                        AND 1 <> (
                            SELECT COUNT_BIG(*) FROM {rows} AS candidate
                            WHERE candidate.DeliveryID = completed.DeliveryID
                              AND candidate.{column} = source.{column}
                              {noRowErrors}
                        )
                  )
                  AND NOT EXISTS (
                      SELECT 1 FROM {rows} AS repeated
                      WHERE repeated.DeliveryID = completed.DeliveryID
                      GROUP BY repeated.{column}
                      HAVING repeated.{column} IS NULL OR COUNT_BIG(*) <> 1
                  )
                ORDER BY completed.DeliveryID DESC
            ) AS retry;
            """;
    }
}
