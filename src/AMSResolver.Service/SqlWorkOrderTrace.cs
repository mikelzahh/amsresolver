using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record WorkOrderPackage(string DeliveryId, DateTime Created, DateTime? Launched,
    DateTime? Completed, bool HasError, long TotalPackages, int OrderStageMask);
public sealed record WorkOrderChannel(string ChannelId, bool Incoming, string MatchScope, bool? InSelection, int? SelectionError,
    IReadOnlyList<WorkOrderPackage> Packages, int? JournalError, GenerationBlock? Block = null);
public sealed record WorkOrderTrace(string? WorkOrderId, bool Ambiguous, IReadOnlyList<WorkOrderChannel> Channels);

public sealed partial class SqlGenerationSource
{
    public async Task<WorkOrderTrace> TraceOrderAsync(string number, IEnumerable<(string ChannelId, bool Incoming)> channels, IReadOnlyDictionary<string, string> mappings, IReadOnlyDictionary<string, string> journalTables, int timeout, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var lookup = new SqlCommand("""
            SELECT TOP (2) WorkOrderID FROM amos.WorkOrder WHERE WONo = @number ORDER BY WorkOrderID;
            """, connection) { CommandTimeout = timeout };
        lookup.Parameters.Add("@number", SqlDbType.NVarChar, 100).Value = number;
        object orderId;
        await using (var rows = await lookup.ExecuteReaderAsync(token))
        {
            if (!await rows.ReadAsync(token))
                return new(null, false, []);
            orderId = rows.GetValue(0);
            if (await rows.ReadAsync(token))
                return new(null, true, []);
        }

        var results = new List<WorkOrderChannel>();
        foreach (var (channel, incoming) in channels)
        {
            var table = journalTables.GetValueOrDefault(channel, channel);
            if (!Identifier().IsMatch(channel) || channel.Length > 100 ||
                !Identifier().IsMatch(table) || table.Length > 100)
            {
                results.Add(new(channel, incoming, "unsupported", null, null, [], null));
                continue;
            }

            var mode = mappings.GetValueOrDefault(channel, "order");
            var match = mode switch
            {
                "order" or "orderStages" => "id_wo_toir = @orderId",
                "plan" => "id_toir = @orderId",
                "equipment" => """
                    id_equipment IN (
                        SELECT u.CompEquipmentID
                        FROM amos.WorkOrder AS w
                        JOIN amos.ComponentUnit AS u ON u.CompID = w.CompID
                        WHERE w.WorkOrderID = @orderId
                    )
                    """,
                _ => null
            };
            if (match is null)
            {
                results.Add(new(channel, incoming, "unsupported", null, null, [], null));
                continue;
            }

            var packages = new List<WorkOrderPackage>();
            int? journalError = null;
            bool? selected = null;
            int? selectionError = null;
            try
            {
                var stageMask = mode == "orderStages" ? """
                    MAX(CASE WHEN CONVERT(varchar(40), r.entityID) LIKE '6%' THEN 1 ELSE 0 END) +
                    MAX(CASE WHEN CONVERT(varchar(40), r.entityID) LIKE '7%' THEN 2 ELSE 0 END) +
                    MAX(CASE WHEN CONVERT(varchar(40), r.entityID) LIKE '8%' THEN 4 ELSE 0 END)
                    """ : "0";
                var rowError = incoming ? "0" : """
                    MAX(CASE WHEN NULLIF(LTRIM(RTRIM(r.LocalException)), N'') IS NOT NULL
                              OR NULLIF(LTRIM(RTRIM(r.ErrText)), N'') IS NOT NULL THEN 1 ELSE 0 END)
                    """;
                await using var journal = Command(connection, $"""
                    WITH Matches AS (
                        SELECT r.DeliveryID,
                            {rowError} AS RowError, {stageMask} AS OrderStageMask
                        FROM web.[{table}] AS r
                        WHERE {match}
                        GROUP BY r.DeliveryID
                    )
                    SELECT TOP (20) p.DeliveryID, p.Created, p.Launched, p.Completed,
                        CAST(CASE WHEN r.RowError = 1 OR NULLIF(LTRIM(RTRIM(p.LocalException)), N'') IS NOT NULL
                            OR NULLIF(LTRIM(RTRIM(p.ErrText)), N'') IS NOT NULL THEN 1 ELSE 0 END AS bit),
                        COUNT_BIG(*) OVER (), r.OrderStageMask
                    FROM Matches AS r
                    JOIN web.Delivery AS p ON p.DeliveryID = r.DeliveryID AND p.ChannelID = @channel
                    ORDER BY p.Created DESC, p.DeliveryID DESC;
                    """, channel, timeout);
                journal.Parameters.AddWithValue("@orderId", orderId);
                await using var records = await journal.ExecuteReaderAsync(token);
                while (await records.ReadAsync(token))
                {
                    packages.Add(new(Convert.ToString(records.GetValue(0), CultureInfo.InvariantCulture)!,
                        records.GetDateTime(1), records.IsDBNull(2) ? null : records.GetDateTime(2),
                        records.IsDBNull(3) ? null : records.GetDateTime(3), records.GetBoolean(4), records.GetInt64(5), records.GetInt32(6)));
                }
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                packages.Clear();
                journalError = error.Number;
            }

            if (!incoming)
            try
            {
                await using var selection = new SqlCommand($"""
                    SELECT CAST(CASE WHEN EXISTS (
                        SELECT 1 FROM web.[v{channel}] WHERE {match}
                    ) THEN 1 ELSE 0 END AS bit);
                    """, connection) { CommandTimeout = timeout };
                selection.Parameters.AddWithValue("@orderId", orderId);
                selected = (bool)(await selection.ExecuteScalarAsync(token))!;
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                selectionError = error.Number;
            }
            var block = !incoming && selected == true ? await ReadBlockAsync(connection, channel, timeout, token) : null;
            results.Add(new(channel, incoming, mode, selected, selectionError, packages, journalError, block));
        }
        return new(Convert.ToString(orderId, CultureInfo.InvariantCulture), false, results);
    }
}
