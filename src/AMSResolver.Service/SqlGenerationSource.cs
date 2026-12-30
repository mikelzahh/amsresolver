using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record GenerationBaseline(DateTime CapturedAt, string? LastDeliveryId,
    long? Candidates, IReadOnlyList<string> Sample, string? CandidateError, GenerationBlock? Block);
public sealed record GenerationBlock(long? Count, IReadOnlyList<string> DeliveryIds, string? Error);
public sealed record NewDelivery(string DeliveryId, DateTime Created);
public sealed record GenerationObservation(DateTime ObservedAt, DateTime CheckedAt,
    long NewPackages, IReadOnlyList<NewDelivery> Packages);

public sealed partial class SqlGenerationSource(string connectionString, bool checkUnresolvedBlock = false)
{
    public async Task<GenerationBaseline> CaptureAsync(string channel, int timeout, CancellationToken token)
    {
        if (!Identifier().IsMatch(channel) || channel.Length > 50)
            throw new ArgumentException("Unsupported channel identifier.");

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        long? count = null;
        var sample = new List<string>();
        string? candidateError = null;
        // Match the grouped eligibility predicate in the installed web.00_GetDelivery.
        var candidateSql = $"""
            WITH Latest AS (
                SELECT entityID, MAX(DeliveryID) AS DeliveryID
                FROM web.[{channel}] GROUP BY entityID
            ), RowState AS (
                SELECT r.entityID, r.DeliveryID,
                    MIN(r.LocalException) AS LocalError, MIN(r.ErrText) AS ErrorText,
                    CASE WHEN MIN(CASE WHEN r.Resolved IS NULL THEN r.LocalException END) IS NULL
                             AND MIN(CASE WHEN r.Resolved IS NULL THEN r.ErrText END) IS NULL
                         THEN MIN(r.Resolved) END AS ResolvedAt
                FROM web.[{channel}] AS r
                JOIN Latest AS l ON l.entityID=r.entityID AND l.DeliveryID=r.DeliveryID
                GROUP BY r.entityID,r.DeliveryID
            ), Candidates AS (
                SELECT v.entityID
                FROM web.[v{channel}] AS v
                LEFT JOIN RowState AS h ON h.entityID=v.entityID
                LEFT JOIN web.Delivery AS p ON p.DeliveryID=h.DeliveryID
                    AND p.ChannelID=@channel AND p.IsResolved=1
                WHERE v.entityID IS NOT NULL AND
                    (h.DeliveryID IS NULL OR h.ResolvedAt IS NOT NULL OR
                     (h.LocalError IS NULL AND h.ErrorText IS NULL AND p.Resolved IS NOT NULL))
                GROUP BY v.entityID
            )
            SELECT TOP (40) entityID, COUNT_BIG(*) OVER() AS CandidateCount
            FROM Candidates ORDER BY entityID;
            """;
        try
        {
            await using var query = Command(connection, candidateSql, channel, timeout);
            await using var rows = await query.ExecuteReaderAsync(token);
            count = 0;
            while (await rows.ReadAsync(token))
            {
                sample.Add(Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!);
                count = rows.GetInt64(1);
            }
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            sample.Clear();
            count = null;
            candidateError = error.Number is 229 or 230
                ? "Нет прав SELECT на представление, строки канала или диагностические поля Delivery."
                : $"Отбор кандидатов недоступен. Ошибка SQL Server ({error.Number}).";
        }

        await using var baseline = Command(connection, """
            SELECT SYSDATETIME(), MAX(DeliveryID) FROM web.Delivery WHERE ChannelID=@channel;
            """, channel, timeout);
        DateTime capturedAt;
        string? latest;
        await using (var watermark = await baseline.ExecuteReaderAsync(token))
        {
            await watermark.ReadAsync(token);
            capturedAt = watermark.GetDateTime(0);
            latest = watermark.IsDBNull(1) ? null :
                Convert.ToString(watermark.GetValue(1), CultureInfo.InvariantCulture);
        }
        var block = await ReadBlockAsync(connection, channel, timeout, token);
        return new(capturedAt, latest, count, sample, candidateError, block);
    }

    private async Task<GenerationBlock?> ReadBlockAsync(SqlConnection connection, string channel, int timeout, CancellationToken token)
    {
        if (!checkUnresolvedBlock)
            return null;

        var ids = new List<string>();
        long count = 0;
        try
        {
            await using var query = Command(connection, """
                SELECT TOP (10) DeliveryID, COUNT_BIG(*) OVER ()
                FROM web.Delivery
                WHERE ChannelID = @channel
                  AND IsResolved = 0 AND ConfirmationResolved IS NULL
                  AND (LocalException IS NOT NULL OR ErrText IS NOT NULL)
                ORDER BY DeliveryID;
                """, channel, timeout);
            await using var rows = await query.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
            {
                ids.Add(Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!);
                count = rows.GetInt64(1);
            }
            return new(count, ids, null);
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            return new(null, [], $"Не удалось проверить блокировку выгрузки (SQL {error.Number}).");
        }
    }


    public async Task<GenerationObservation> ObserveAsync(string channel, decimal? baselineId,
        DateTime capturedAt, DateTime launchAt, int timeout, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var query = Command(connection, """
            DECLARE @now datetime2(7)=SYSDATETIME();
            SELECT @now;
            SELECT TOP (40) DeliveryID, Created, COUNT_BIG(*) OVER() AS NewPackageCount
            FROM web.Delivery
            WHERE ChannelID=@channel AND (@baselineId IS NULL OR DeliveryID>@baselineId)
                AND Created>=@launch AND Created<=@now
            ORDER BY Created,DeliveryID;
            """, channel, timeout);
        var id = query.Parameters.Add("@baselineId", SqlDbType.Decimal);
        id.Precision = 29;
        id.Scale = 0;
        id.Value = baselineId ?? (object)DBNull.Value;
        query.Parameters.Add("@launch", SqlDbType.DateTime2).Value = launchAt;
        await using var rows = await query.ExecuteReaderAsync(token);
        await rows.ReadAsync(token);
        var now = rows.GetDateTime(0);
        if (launchAt < capturedAt || launchAt > now)
            throw new ArgumentException("Время запуска должно быть между снимком и текущим временем SQL Server.");

        await rows.NextResultAsync(token);
        var packages = new List<NewDelivery>();
        long count = 0;
        while (await rows.ReadAsync(token))
        {
            packages.Add(new(Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!,
                rows.GetDateTime(1)));
            count = rows.GetInt64(2);
        }
        return new(launchAt, now, count, packages);
    }

    private static SqlCommand Command(SqlConnection connection, string sql, string channel, int timeout)
    {
        var command = new SqlCommand(sql, connection) { CommandTimeout = timeout };
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = channel;
        return command;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z")]
    private static partial Regex Identifier();
}
