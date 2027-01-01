using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record PilotTotals(long Packages, long Launched, long Completed, long PackageErrors,
    long PackagesWithoutRows, long WithoutLaunch, long LaunchedWithoutCompletion,
    long ChannelRows, long Orders, long RowErrors, long EarlyErrors);
public sealed record PilotPackage(string Delivery, DateTime Created, DateTime? Launched,
    DateTime? Completed, long RowsInPackage, bool HasError);
public sealed record PilotRow(string? Delivery, string? Entity, string? Item, string? WorkOrder,
    DateTime Created, bool HasError);
public sealed record PilotError(string Observation, DateTime Created);
public sealed record OverdueQueueKey(string DeliveryId, string? EntityId, string? ItemId, string? WorkOrderId);
public sealed record OverdueQueue(int ThresholdMinutes, long Count, long? OldestAgeSeconds,
    IReadOnlyList<OverdueQueueKey> Keys);
public sealed record RunObservation(string Id, bool Completed, long AgeSeconds);
public sealed record MissingDocument(string DocumentKey, string EventKey);
public sealed record QueuePrerequisite(string Source, int? ErrorCode, long? MissingCount,
    IReadOnlyList<string> MissingWorkOrders);
public sealed record QueueReconciliation(long Expected, long Matched, IReadOnlyList<MissingDocument> MissingKeys)
{
    public long Missing => Expected - Matched;
    public QueuePrerequisite? Prerequisite { get; init; }
}
public sealed record PilotDetail(string Channel, DateOnly From, DateOnly To, string Period,
    DateTime? LatestPackage, PilotTotals Totals, IReadOnlyList<PilotPackage> Packages,
    IReadOnlyList<PilotRow> Rows, IReadOnlyList<PilotError> Early, DateTimeOffset CapturedAt)
{
    public long? Expected => Reconciliation?.Expected;
    public long? Sent => null;
    public OverdueQueue? Queue { get; init; }
    public QueueReconciliation? Reconciliation { get; init; }
}

public sealed class SqlPilotSource(string connectionString)
{
    public async Task<PilotDetail> ReadAsync(RouteProfile route, string period, int queryTimeout,
        CancellationToken token, DateTime? monthStart = null, DateTime? monthEnd = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = new SqlCommand(route.Sql, connection) { CommandTimeout = queryTimeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = route.ChannelId;
        command.Parameters.Add("@code", SqlDbType.NVarChar, 30).Value = route.Code;
        command.Parameters.Add("@element", SqlDbType.NVarChar, 100).Value = route.ErrorElement ?? (object)DBNull.Value;
        command.Parameters.Add("@latestPeriod", SqlDbType.Bit).Value = period == "latest";
        command.Parameters.Add("@monthStart", SqlDbType.Date).Value = (object?)monthStart ?? DBNull.Value;
        command.Parameters.Add("@monthEnd", SqlDbType.Date).Value = (object?)monthEnd ?? DBNull.Value;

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
            details.Add(new(ReadKey(reader, 0), ReadKey(reader, 1), ReadKey(reader, 2), ReadKey(reader, 3),
                reader.GetDateTime(4), reader.GetBoolean(5)));

        await reader.NextResultAsync(token);
        await ExpectRowAsync(reader, token);
        totals = totals with { EarlyErrors = reader.GetInt64(0) };

        await reader.NextResultAsync(token);
        var early = new List<PilotError>();
        while (await reader.ReadAsync(token))
            early.Add(new(ReadKey(reader, 0)!, reader.GetDateTime(1)));

        await reader.DisposeAsync();
        var queue = route.QueueCheck is null ? null : await ReadQueueAsync(connection, route, queryTimeout, token);
        var reconciliation = route.ReconciliationSql is null ? null
            : await ReadReconciliationAsync(connection, route, from, to, queryTimeout, token);
        return new(route.Code, from, to, period, latest, totals, packages, details, early, DateTimeOffset.UtcNow)
        {
            Queue = queue,
            Reconciliation = reconciliation
        };
    }

    private static async Task<QueueReconciliation> ReadReconciliationAsync(SqlConnection connection,
        RouteProfile route, DateOnly from, DateOnly to, int queryTimeout, CancellationToken token)
    {
        await using var command = new SqlCommand(route.ReconciliationSql, connection) { CommandTimeout = queryTimeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = route.ChannelId;
        command.Parameters.Add("@from", SqlDbType.Date).Value = from.ToDateTime(TimeOnly.MinValue);
        command.Parameters.Add("@toExclusive", SqlDbType.Date).Value = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        await using var reader = await command.ExecuteReaderAsync(token);
        await ExpectRowAsync(reader, token);
        var expected = reader.GetInt64(0);
        var matched = reader.GetInt64(1);
        if (matched < 0 || expected < matched || !await reader.NextResultAsync(token))
            throw new InvalidOperationException("Invalid M08 result.");

        var missing = new List<MissingDocument>();
        while (await reader.ReadAsync(token))
        {
            var documentKey = ReadKey(reader, 0);
            var eventKey = ReadKey(reader, 1);
            if (string.IsNullOrWhiteSpace(documentKey) || string.IsNullOrWhiteSpace(eventKey))
                throw new InvalidOperationException("M08 requires document and event keys.");
            missing.Add(new(documentKey, eventKey));
        }
        if (missing.Count > expected - matched || (expected > matched && missing.Count == 0))
            throw new InvalidOperationException("Invalid M08 missing-key result.");
        QueuePrerequisite? prerequisite = null;
        if (await reader.NextResultAsync(token))
        {
            await ExpectRowAsync(reader, token);
            var source = reader.GetString(0);
            int? errorCode = reader.IsDBNull(1) ? null : reader.GetInt32(1);
            long? missingCount = reader.IsDBNull(2) ? null : reader.GetInt64(2);
            if (!await reader.NextResultAsync(token))
                throw new InvalidOperationException("M08 prerequisite result lacks its key list.");
            var orders = new List<string>();
            while (await reader.ReadAsync(token))
                orders.Add(ReadKey(reader, 0) ?? throw new InvalidOperationException("M08 prerequisite requires a work order key."));
            if ((errorCode.HasValue && (missingCount.HasValue || orders.Count != 0)) ||
                (!errorCode.HasValue && (!missingCount.HasValue || missingCount < orders.Count)))
                throw new InvalidOperationException("Invalid M08 prerequisite result.");
            prerequisite = new(source, errorCode, missingCount, orders);
        }
        return new(expected, matched, missing) { Prerequisite = prerequisite };
    }

    public async Task<OverdueQueue> ReadQueueAsync(RouteProfile route, int queryTimeout, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        return await ReadQueueAsync(connection, route, queryTimeout, token);
    }

    public async Task<string?> ReadFinalErrorAsync(RouteProfile route, int queryTimeout, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = new SqlCommand(route.FinalErrorSql, connection) { CommandTimeout = queryTimeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = route.ChannelId;
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            return null;

        var stage = reader.GetString(0);
        var code = reader.GetString(1);
        var documentKey = ReadKey(reader, 2);
        if (string.IsNullOrWhiteSpace(stage) || string.IsNullOrWhiteSpace(code) ||
            string.IsNullOrWhiteSpace(documentKey))
            throw new InvalidOperationException("M06 requires a stage, error code and document key.");
        var detail = $"Этап: {stage}; код: {code}; ключ: {documentKey}.";
        return detail.Length <= 400 ? detail : detail[..400];
    }

    public async Task<IReadOnlyList<RunObservation>> ReadRunsAsync(RouteProfile route, RouteRunCheck check,
        IReadOnlyList<string> openRunIds, int queryTimeout, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = new SqlCommand(check.Sql, connection) { CommandTimeout = queryTimeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = route.ChannelId;
        command.Parameters.Add("@thresholdMinutes", SqlDbType.Int).Value = check.ThresholdMinutes;
        command.Parameters.Add("@openRunIds", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(openRunIds);
        await using var reader = await command.ExecuteReaderAsync(token);
        var runs = new List<RunObservation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(token))
        {
            var id = ReadKey(reader, 0);
            if (string.IsNullOrWhiteSpace(id) || id.Length > 100 || !seen.Add(id))
                throw new InvalidOperationException("The schedule or run check requires a unique identifier of at most 100 characters.");
            runs.Add(new(id, reader.GetBoolean(1), reader.GetInt64(2)));
        }
        return runs;
    }

    private static async Task<OverdueQueue> ReadQueueAsync(SqlConnection connection, RouteProfile route,
        int queryTimeout, CancellationToken token)
    {
        var check = route.QueueCheck ?? throw new InvalidOperationException("M07 is not configured for this route.");
        await using var queueCommand = new SqlCommand(check.Sql, connection) { CommandTimeout = queryTimeout };
        queueCommand.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = route.ChannelId;
        queueCommand.Parameters.Add("@thresholdMinutes", SqlDbType.Int).Value = check.ThresholdMinutes;
        await using var queueReader = await queueCommand.ExecuteReaderAsync(token);
        long count = 0;
        long? oldestAgeSeconds = null;
        var keys = new List<OverdueQueueKey>();
        while (await queueReader.ReadAsync(token))
        {
            if (keys.Count == 0)
            {
                count = queueReader.GetInt64(0);
                oldestAgeSeconds = queueReader.GetInt64(1);
            }
            keys.Add(new(ReadKey(queueReader, 2)!, ReadKey(queueReader, 3),
                ReadKey(queueReader, 4), ReadKey(queueReader, 5)));
        }
        return new(check.ThresholdMinutes, count, oldestAgeSeconds, keys);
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
