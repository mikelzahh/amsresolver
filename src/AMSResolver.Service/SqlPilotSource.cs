using System.Data;
using System.Globalization;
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
public sealed record PilotDetail(string Channel, DateOnly From, DateOnly To, string Period,
    DateTime? LatestPackage, PilotTotals Totals, IReadOnlyList<PilotPackage> Packages,
    IReadOnlyList<PilotRow> Rows, IReadOnlyList<PilotError> Early, DateTimeOffset CapturedAt)
{
    public long? Expected => null;
    public long? Sent => null;
}

public sealed class SqlPilotSource(string connectionString)
{
    public async Task<PilotDetail> ReadAsync(RouteProfile route, string period, int queryTimeout,
        CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = new SqlCommand(route.Sql, connection) { CommandTimeout = queryTimeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = route.ChannelId;
        command.Parameters.Add("@code", SqlDbType.NVarChar, 30).Value = route.Code;
        command.Parameters.Add("@element", SqlDbType.NVarChar, 100).Value = route.ErrorElement ?? (object)DBNull.Value;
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
            details.Add(new(ReadKey(reader, 0), ReadKey(reader, 1), ReadKey(reader, 2), ReadKey(reader, 3),
                reader.GetDateTime(4), reader.GetBoolean(5)));

        await reader.NextResultAsync(token);
        await ExpectRowAsync(reader, token);
        totals = totals with { EarlyErrors = reader.GetInt64(0) };

        await reader.NextResultAsync(token);
        var early = new List<PilotError>();
        while (await reader.ReadAsync(token))
            early.Add(new(ReadKey(reader, 0)!, reader.GetDateTime(1)));

        return new(route.Code, from, to, period, latest, totals, packages, details, early, DateTimeOffset.UtcNow);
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
