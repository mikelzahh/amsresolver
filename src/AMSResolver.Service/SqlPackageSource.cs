using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record PackageBody(string? Body, bool TooLarge);
public sealed record PackageEntry(string DeliveryId, DateTime Created, DateTime? Launched,
    DateTime? Completed, bool HasError);
public sealed record PackageLine(string? Event, string? Item, string? Document, bool HasError);
public sealed record PackageLines(string? Error, IReadOnlyList<PackageLine> Rows, bool Truncated);

public sealed partial class SqlPackageSource(string connectionString)
{
    internal static bool TryParseId(string? value, out decimal id) =>
        decimal.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    public async Task<PackageBody?> ReadBodyAsync(string channel, decimal id, int timeout, CancellationToken token)
    {
        const string sql = """
            SELECT CASE WHEN DATALENGTH(body.Text) <= 2097152 THEN body.Text END,
                   CAST(CASE WHEN DATALENGTH(body.Text) > 2097152 THEN 1 ELSE 0 END AS bit)
            FROM web.Delivery AS p
            CROSS APPLY (SELECT CONVERT(nvarchar(max), p.Body1) AS Text) AS body
            WHERE (p.ChannelID = @channel OR REPLACE(p.ChannelID, N'-', N'_') = REPLACE(@channel, N'-', N'_'))
              AND p.DeliveryID = @delivery;
            """;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = timeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = channel;
        var delivery = command.Parameters.Add("@delivery", SqlDbType.Decimal);
        delivery.Precision = 29;
        delivery.Scale = 0;
        delivery.Value = id;
        await using var rows = await command.ExecuteReaderAsync(token);
        return await rows.ReadAsync(token)
            ? new(rows.IsDBNull(0) ? null : rows.GetString(0), rows.GetBoolean(1))
            : null;
    }

    public async Task<IReadOnlyList<PackageEntry>> ReadAsync(string channel, decimal? id,
        int timeout, CancellationToken token)
    {
        const string sql = """
            SELECT TOP (100) DeliveryID, Created, Launched, Completed,
                CAST(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(LocalException)),N''),
                                        NULLIF(LTRIM(RTRIM(ErrText)),N''),
                                        NULLIF(LTRIM(RTRIM(ErrConfirm)),N'')) IS NOT NULL
                          THEN 1 ELSE 0 END AS bit)
            FROM web.Delivery
            WHERE ChannelID=@channel AND (@delivery IS NULL OR DeliveryID=@delivery)
            ORDER BY Created DESC, DeliveryID DESC;
            """;
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = Create(connection, sql, channel, id, timeout);
        await using var reader = await command.ExecuteReaderAsync(token);
        var packages = new List<PackageEntry>();
        while (await reader.ReadAsync(token))
            packages.Add(new(Key(reader, 0)!, reader.GetDateTime(1), Date(reader, 2),
                Date(reader, 3), reader.GetBoolean(4)));
        return packages;
    }

    public async Task<PackageLines> ReadRowsAsync(RouteProfile route, string channel, decimal id,
        int timeout, CancellationToken token)
    {
        if (route.RowsTable is null || route.SqlKeys.Package is null)
            return new("В профиле нет таблицы строк пакета.", [], false);

        // These identifiers were validated and quoted while loading the profile.
        var sql = $"""
            SELECT TOP (101) r.{route.SqlKeys.Event}, r.{route.SqlKeys.Item}, r.{route.SqlKeys.Order},
                CAST(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(r.LocalException)),N''),
                                        NULLIF(LTRIM(RTRIM(r.ErrText)),N'')) IS NOT NULL
                          THEN 1 ELSE 0 END AS bit)
            FROM {route.RowsTable} AS r
            JOIN web.Delivery AS p ON p.DeliveryID=r.{route.SqlKeys.Package}
            WHERE p.ChannelID=@channel AND p.DeliveryID=@delivery
            ORDER BY r.{route.SqlKeys.Event}, r.{route.SqlKeys.Item}, r.{route.SqlKeys.Order};
            """;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await SqlSourceConnection.OpenAsync(connection, token);
            await using var command = Create(connection, sql, channel, id, timeout);
            await using var reader = await command.ExecuteReaderAsync(token);
            var lines = new List<PackageLine>();
            while (await reader.ReadAsync(token))
                lines.Add(new(Key(reader, 0), Key(reader, 1), Key(reader, 2), reader.GetBoolean(3)));
            return new(null, lines.Take(100).ToArray(), lines.Count > 100);
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            return new(error.Number is 229 or 230 ? "Нет прав SELECT на поля строк этого пакета."
                : $"Строки пакета недоступны. Ошибка SQL Server ({error.Number}).", [], false);
        }
    }

    private static SqlCommand Create(SqlConnection connection, string sql, string channel, decimal? id, int timeout)
    {
        var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeout };
        cmd.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = channel;
        var delivery = cmd.Parameters.Add("@delivery", SqlDbType.Decimal);
        delivery.Precision = 29;
        delivery.Scale = 0;
        delivery.Value = id ?? (object)DBNull.Value;
        return cmd;
    }

    private static string? Key(SqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture);

    private static DateTime? Date(SqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetDateTime(index);
}
