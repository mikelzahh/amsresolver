using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record PilotTotals(long Packages, long Launched, long Completed, long PackageErrors,
    long PackagesWithoutRows, long WithoutLaunch, long LaunchedWithoutCompletion,
    long ChannelRows, long Orders, long RowErrors, long EarlyErrors);
public sealed record PilotPackage(string Delivery, DateTime Created, DateTime? Launched,
    DateTime? Completed, long RowsInPackage, bool HasError);
public sealed record PilotRow(string Delivery, string? Entity, string? Item, string? WorkOrder,
    DateTime Created, bool HasError);
public sealed record PilotError(string Observation, DateTime Created);
public sealed record PilotDetail(string Channel, DateOnly From, DateOnly To, string Period,
    DateTime? LatestPackage, PilotTotals Totals, IReadOnlyList<PilotPackage> Packages,
    IReadOnlyList<PilotRow> Rows, IReadOnlyList<PilotError> Early, DateTimeOffset CapturedAt)
{
    public long? Expected => null;
    public long? Sent => null;
}

public sealed class SqlPilotSource(string connectionString)
{
    private static readonly IReadOnlyDictionary<string, string> PilotChannels =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["217"] = "217_WORKORDER-TOIR-GDP",
            ["219"] = "219_TMCUSED-TOIR-GDP",
            ["220"] = "220_LOGDISCIPLINE-TOIR-GDP"
        };

    public static bool Supports(string code) => PilotChannels.ContainsKey(code);

    public async Task<PilotDetail> ReadAsync(string code, string period, int queryTimeout,
        CancellationToken token)
    {
        var channel = PilotChannels[code];
        // Table identifiers come from the fixed catalog above. Period and keys are bound parameters.
        var table = $"web.[{channel}]";
        const string packageError = """
            COALESCE(NULLIF(LTRIM(RTRIM(p.LocalException)), N''),
                     NULLIF(LTRIM(RTRIM(p.ErrText)), N'')) IS NOT NULL
            """;
        const string rowError = """
            COALESCE(NULLIF(LTRIM(RTRIM(r.LocalException)), N''),
                     NULLIF(LTRIM(RTRIM(r.ErrText)), N'')) IS NOT NULL
            """;
        var sql = $"""
            DECLARE @latest datetime = (SELECT MAX(Created) FROM web.Delivery WHERE ChannelID=@channel);
            DECLARE @lastDay date = COALESCE(CASE WHEN @latestPeriod=1 THEN CAST(@latest AS date) END,
                                             CAST(GETDATE() AS date));
            DECLARE @start date = DATEADD(day,-6,@lastDay), @end date = DATEADD(day,1,@lastDay);
            SELECT @start, @lastDay, @latest;

            WITH PackageFacts AS (
                SELECT p.Launched, p.Completed,
                    CASE WHEN {packageError} THEN 1 ELSE 0 END AS HasError,
                    CASE WHEN EXISTS (SELECT 1 FROM {table} AS r WHERE r.DeliveryID=p.DeliveryID)
                         THEN 1 ELSE 0 END AS HasRows
                FROM web.Delivery AS p
                WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end
            )
            SELECT COUNT_BIG(*), COUNT_BIG(Launched), COUNT_BIG(Completed),
                COUNT_BIG(CASE WHEN HasError=1 THEN 1 END),
                COUNT_BIG(CASE WHEN HasRows=0 THEN 1 END),
                COUNT_BIG(CASE WHEN Launched IS NULL THEN 1 END),
                COUNT_BIG(CASE WHEN Launched IS NOT NULL AND Completed IS NULL THEN 1 END)
            FROM PackageFacts;

            SELECT COUNT_BIG(*), COUNT_BIG(DISTINCT r.id_wo_toir),
                COUNT_BIG(CASE WHEN {rowError} THEN 1 END)
            FROM {table} AS r JOIN web.Delivery AS p ON p.DeliveryID=r.DeliveryID
            WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end;

            SELECT TOP (40) p.DeliveryID, p.Created, p.Launched, p.Completed, r.RowsInPackage,
                CAST(CASE WHEN {packageError} THEN 1 ELSE 0 END AS bit)
            FROM web.Delivery AS p
            CROSS APPLY (SELECT COUNT_BIG(*) AS RowsInPackage FROM {table} AS r
                         WHERE r.DeliveryID=p.DeliveryID) AS r
            WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end
            ORDER BY CASE WHEN {packageError} OR r.RowsInPackage=0 OR p.Launched IS NULL
                               OR p.Completed IS NULL THEN 0 ELSE 1 END, p.Created DESC, p.DeliveryID DESC;

            SELECT TOP (40) r.DeliveryID, r.entityID, r.itemID, r.id_wo_toir, p.Created,
                CAST(CASE WHEN {rowError} THEN 1 ELSE 0 END AS bit) AS HasError
            FROM {table} AS r JOIN web.Delivery AS p ON p.DeliveryID=r.DeliveryID
            WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end
            ORDER BY HasError DESC, p.Created DESC, r.DeliveryID DESC, r.itemID DESC;

            SELECT COUNT_BIG(*) FROM web.DeliveryWeAreGo
            WHERE Num=@code AND RTRIM(Element)=@element AND Created>=@start AND Created<@end
                AND NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL;

            SELECT TOP (40) WeAreGoID, Created FROM web.DeliveryWeAreGo
            WHERE Num=@code AND RTRIM(Element)=@element AND Created>=@start AND Created<@end
                AND NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL
            ORDER BY Created DESC, WeAreGoID DESC;
            """;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = queryTimeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = channel;
        command.Parameters.Add("@code", SqlDbType.VarChar, 3).Value = code;
        command.Parameters.Add("@element", SqlDbType.NVarChar, 100).Value = channel[4..].Replace('-', '_');
        command.Parameters.Add("@latestPeriod", SqlDbType.Bit).Value = period == "latest";

        await using var reader = await command.ExecuteReaderAsync(token);
        await ExpectRowAsync(reader, token);
        var from = DateOnly.FromDateTime(reader.GetDateTime(0));
        var to = DateOnly.FromDateTime(reader.GetDateTime(1));
        var latest = ReadDate(reader, 2);

        await reader.NextResultAsync(token);
        await ExpectRowAsync(reader, token);
        var totals = new PilotTotals(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), 0, 0, 0, 0);

        await reader.NextResultAsync(token);
        await ExpectRowAsync(reader, token);
        totals = totals with
        {
            ChannelRows = reader.GetInt64(0), Orders = reader.GetInt64(1), RowErrors = reader.GetInt64(2)
        };

        await reader.NextResultAsync(token);
        var packages = new List<PilotPackage>();
        while (await reader.ReadAsync(token))
            packages.Add(new(ReadKey(reader, 0)!, reader.GetDateTime(1), ReadDate(reader, 2),
                ReadDate(reader, 3), reader.GetInt64(4), reader.GetBoolean(5)));

        await reader.NextResultAsync(token);
        var details = new List<PilotRow>();
        while (await reader.ReadAsync(token))
            details.Add(new(ReadKey(reader, 0)!, ReadKey(reader, 1), ReadKey(reader, 2), ReadKey(reader, 3),
                reader.GetDateTime(4), reader.GetBoolean(5)));

        await reader.NextResultAsync(token);
        await ExpectRowAsync(reader, token);
        totals = totals with { EarlyErrors = reader.GetInt64(0) };

        await reader.NextResultAsync(token);
        var early = new List<PilotError>();
        while (await reader.ReadAsync(token))
            early.Add(new(ReadKey(reader, 0)!, reader.GetDateTime(1)));

        return new(code, from, to, period, latest, totals, packages, details, early, DateTimeOffset.UtcNow);
    }

    private static async Task ExpectRowAsync(SqlDataReader reader, CancellationToken token)
    {
        if (!await reader.ReadAsync(token))
            throw new InvalidOperationException("SQL pilot summary did not return a row.");
    }

    private static DateTime? ReadDate(SqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetDateTime(index);

    private static string? ReadKey(SqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture);
}
