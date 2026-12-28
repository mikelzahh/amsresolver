using System.Data;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record HistoryCheck(string Key, string Rule, bool Succeeded, string? Detail = null);
public sealed record PollLog(long Id, string CheckKey, string Rule, DateTime ObservedAt,
    bool Succeeded, string? Detail);
public sealed record IncidentLog(long Id, string CheckKey, string Rule, DateTime OpenedAt,
    DateTime LastFailureAt, DateTime? ResolvedAt, string? Detail);

public sealed class SqlHistoryStore(string? connectionString, ILogger<SqlHistoryStore> logger)
{
    private string? lastWriteError;
    public bool Configured => connectionString is not null;
    public async Task<IReadOnlyList<string>> OpenRunIdsAsync(string prefix, string rule, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("""
            SELECT CheckKey FROM dbo.Incident
            WHERE [Rule]=@rule AND ResolvedAt IS NULL AND LEFT(CheckKey, LEN(@prefix))=@prefix
            """, connection) { CommandTimeout = 5 };
        command.Parameters.Add("@prefix", SqlDbType.NVarChar, 160).Value = prefix;
        command.Parameters.Add("@rule", SqlDbType.Char, 3).Value = rule;
        await using var reader = await command.ExecuteReaderAsync(token);
        var ids = new List<string>();
        while (await reader.ReadAsync(token))
            ids.Add(reader.GetString(0)[prefix.Length..]);
        return ids;
    }
    public string? LastWriteError => Volatile.Read(ref lastWriteError);

    public async Task RecordAsync(HistoryCheck check, CancellationToken token)
    {
        if (!Configured)
            return;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            await using var cmd = new SqlCommand("dbo.RecordMonitorCheck", connection)
            {
                CommandType = CommandType.StoredProcedure, CommandTimeout = 5
            };
            cmd.Parameters.Add("@CheckKey", SqlDbType.NVarChar, 160).Value = check.Key;
            cmd.Parameters.Add("@Rule", SqlDbType.Char, 3).Value = check.Rule;
            cmd.Parameters.Add("@Succeeded", SqlDbType.Bit).Value = check.Succeeded;
            cmd.Parameters.Add("@Detail", SqlDbType.NVarChar, 400).Value = check.Detail ?? (object)DBNull.Value;
            await cmd.ExecuteNonQueryAsync(token);
            Volatile.Write(ref lastWriteError, null);
        }
        catch (SqlException error)
        {
            var message = $"Хранилище истории SQL Server недоступно ({error.Number}).";
            Volatile.Write(ref lastWriteError, message);
            logger.LogWarning("History write failed for {CheckKey}: SQL {Code}", check.Key, error.Number);
        }
    }

    public Task<IReadOnlyList<PollLog>> PollsAsync(int limit, CancellationToken token) =>
        ReadAsync("""
            SELECT TOP (@limit) Id, CheckKey, [Rule], ObservedAt, Succeeded, Detail
            FROM dbo.PollHistory ORDER BY Id DESC
            """, limit, row => new PollLog(row.GetInt64(0), row.GetString(1), row.GetString(2),
                Utc(row, 3), row.GetBoolean(4), Optional(row, 5)), token);

    public Task<IReadOnlyList<IncidentLog>> IncidentsAsync(int limit, CancellationToken token) =>
        ReadAsync("""
            SELECT TOP (@limit) Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
            FROM dbo.Incident ORDER BY Id DESC
            """, limit, row => new IncidentLog(row.GetInt64(0), row.GetString(1), row.GetString(2),
                Utc(row, 3), Utc(row, 4), row.IsDBNull(5) ? null : Utc(row, 5), Optional(row, 6)), token);

    public Task<IReadOnlyList<IncidentLog>> TestNotificationIncidentsAsync(string key, CancellationToken token) =>
        ReadAsync("""
            SELECT Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
            FROM dbo.Incident WHERE CheckKey = @key ORDER BY Id
            """, 200, row => new IncidentLog(row.GetInt64(0), row.GetString(1), row.GetString(2),
                Utc(row, 3), Utc(row, 4), row.IsDBNull(5) ? null : Utc(row, 5), Optional(row, 6)), token, key);

    private async Task<IReadOnlyList<T>> ReadAsync<T>(string sql, int limit,
        Func<SqlDataReader, T> map, CancellationToken token, string? key = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 5 };
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = Math.Clamp(limit, 1, 200);
        if (key is not null)
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 160).Value = key;
        await using var reader = await cmd.ExecuteReaderAsync(token);
        var rows = new List<T>();
        while (await reader.ReadAsync(token))
            rows.Add(map(reader));
        return rows;
    }

    private static DateTime Utc(SqlDataReader reader, int index) =>
        DateTime.SpecifyKind(reader.GetDateTime(index), DateTimeKind.Utc);

    private static string? Optional(SqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);
}
