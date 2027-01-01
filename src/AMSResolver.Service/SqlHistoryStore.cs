using System.Data;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record HistoryCheck(string Key, string Rule, bool Succeeded, string? Detail = null);
public sealed record PollLog(long Id, string CheckKey, string Rule, DateTime ObservedAt,
    bool Succeeded, string? Detail);
public sealed record IncidentLog(long Id, string CheckKey, string Rule, DateTime OpenedAt,
    DateTime LastFailureAt, DateTime? ResolvedAt, string? Detail);

public sealed class SqlHistoryStore(string? connectionString, ILogger<SqlHistoryStore> logger) : IHistoryStore
{
    private readonly SemaphoreSlim schemaGate = new(1, 1);
    private int operationalTablesReady;
    private long retryOperationalTablesAfter;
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

    public Task<IReadOnlyList<IncidentLog>> IncidentsAsync(int limit, CancellationToken token, bool openOnly = false, long? id = null) =>
        ReadAsync(openOnly || id.HasValue ? """
            SELECT Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
            FROM dbo.Incident
            WHERE (@incident IS NULL OR Id = @incident) AND (@open = 0 OR ResolvedAt IS NULL)
            ORDER BY Id DESC
            """ : """
            SELECT TOP (@limit) Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
            FROM dbo.Incident ORDER BY Id DESC
            """, limit, row => new IncidentLog(row.GetInt64(0), row.GetString(1), row.GetString(2),
                Utc(row, 3), Utc(row, 4), row.IsDBNull(5) ? null : Utc(row, 5), Optional(row, 6)), token, incidentId: id, openOnly: openOnly);

    public async Task<int?> OpenIncidentCountAsync(CancellationToken token)
    {
        if (!Configured)
            return null;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            await using var command = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.Incident WHERE ResolvedAt IS NULL;", connection)
                { CommandTimeout = 5 };
            var value = await command.ExecuteScalarAsync(token);
            return value is int count ? count : Convert.ToInt32(value);
        }
        catch (SqlException)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<IncidentLog>> TestNotificationIncidentsAsync(string key, CancellationToken token) =>
        ReadAsync("""
            SELECT Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
            FROM dbo.Incident WHERE CheckKey = @key ORDER BY Id
            """, 200, row => new IncidentLog(row.GetInt64(0), row.GetString(1), row.GetString(2),
                Utc(row, 3), Utc(row, 4), row.IsDBNull(5) ? null : Utc(row, 5), Optional(row, 6)), token, key);

    public Task<IReadOnlyList<IncidentLog>> NotificationIncidentsAsync(DateTime since, string? key, CancellationToken token) =>
        ReadAsync("""
            SELECT Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
            FROM dbo.Incident
            WHERE (OpenedAt >= @since OR ResolvedAt >= @since)
              AND (@key IS NULL OR CheckKey = @key)
            ORDER BY Id
            """, 200, row => new IncidentLog(row.GetInt64(0), row.GetString(1), row.GetString(2),
                Utc(row, 3), Utc(row, 4), row.IsDBNull(5) ? null : Utc(row, 5), Optional(row, 6)), token, key, since);

    // --- Operational Tables (IncidentNote, MaintenanceWindow, ProfileAudit) with graceful fallback ---

    private async Task<bool> EnsureOperationalTablesAsync(SqlConnection connection, CancellationToken token)
    {
        if (Volatile.Read(ref operationalTablesReady) == 1) return true;
        if (Environment.TickCount64 < Volatile.Read(ref retryOperationalTablesAfter)) return false;

        await schemaGate.WaitAsync(token);
        try
        {
            if (Volatile.Read(ref operationalTablesReady) == 1) return true;
            if (Environment.TickCount64 < Volatile.Read(ref retryOperationalTablesAfter)) return false;

            const string ddl = """
                IF OBJECT_ID('dbo.IncidentNote', 'U') IS NULL
                CREATE TABLE dbo.IncidentNote (
                    IncidentId BIGINT NOT NULL PRIMARY KEY,
                    Status NVARCHAR(32) NOT NULL,
                    Author NVARCHAR(80) NOT NULL,
                    Comment NVARCHAR(500) NOT NULL,
                    UpdatedAtUtc DATETIME2 NOT NULL
                );
                IF OBJECT_ID('dbo.MaintenanceWindow', 'U') IS NULL
                CREATE TABLE dbo.MaintenanceWindow (
                    Id NVARCHAR(32) NOT NULL PRIMARY KEY,
                    Name NVARCHAR(120) NOT NULL,
                    StartUtc DATETIME2 NOT NULL,
                    EndUtc DATETIME2 NOT NULL,
                    Enabled BIT NOT NULL DEFAULT 1
                );
                IF OBJECT_ID('dbo.ProfileAudit', 'U') IS NULL
                CREATE TABLE dbo.ProfileAudit (
                    VersionId NVARCHAR(64) NOT NULL PRIMARY KEY,
                    SavedAtUtc DATETIME2 NOT NULL,
                    Author NVARCHAR(80) NOT NULL,
                    Action NVARCHAR(32) NOT NULL,
                    ProfileCode NVARCHAR(64) NOT NULL,
                    Summary NVARCHAR(300) NOT NULL,
                    Revision NVARCHAR(64) NOT NULL,
                    SnapshotJson NVARCHAR(MAX) NOT NULL
                );
                """;
            await using var cmd = new SqlCommand(ddl, connection) { CommandTimeout = 10 };
            await cmd.ExecuteNonQueryAsync(token);
            Volatile.Write(ref operationalTablesReady, 1);
            return true;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Operational SQL tables unavailable (SQL {Code}); using local JSON fallback.", error.Number);
            Volatile.Write(ref retryOperationalTablesAfter, Environment.TickCount64 + 60_000);
            return false;
        }
        finally
        {
            schemaGate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<long, IncidentNote>?> ReadIncidentNotesAsync(CancellationToken token)
    {
        if (!Configured) return null;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return null;

            await using var cmd = new SqlCommand(
                "SELECT IncidentId, Status, Author, Comment, UpdatedAtUtc FROM dbo.IncidentNote", connection)
            { CommandTimeout = 5 };
            await using var reader = await cmd.ExecuteReaderAsync(token);
            var map = new Dictionary<long, IncidentNote>();
            while (await reader.ReadAsync(token))
            {
                var id = reader.GetInt64(0);
                map[id] = new IncidentNote(
                    id, reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    new DateTimeOffset(Utc(reader, 4)));
            }
            return map;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to read IncidentNote from SQL (SQL {Code}).", error.Number);
            return null;
        }
    }

    public async Task<bool> SaveIncidentNoteAsync(IncidentNote note, CancellationToken token)
    {
        if (!Configured) return false;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return false;

            const string sql = """
                IF EXISTS (SELECT 1 FROM dbo.IncidentNote WHERE IncidentId = @id)
                    UPDATE dbo.IncidentNote SET Status = @status, Author = @author, Comment = @comment, UpdatedAtUtc = @updated WHERE IncidentId = @id;
                ELSE
                    INSERT INTO dbo.IncidentNote (IncidentId, Status, Author, Comment, UpdatedAtUtc) VALUES (@id, @status, @author, @comment, @updated);
                """;
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 5 };
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = note.IncidentId;
            cmd.Parameters.Add("@status", SqlDbType.NVarChar, 32).Value = note.Status;
            cmd.Parameters.Add("@author", SqlDbType.NVarChar, 80).Value = note.Author;
            cmd.Parameters.Add("@comment", SqlDbType.NVarChar, 500).Value = note.Comment;
            cmd.Parameters.Add("@updated", SqlDbType.DateTime2).Value = note.UpdatedAtUtc.UtcDateTime;
            await cmd.ExecuteNonQueryAsync(token);
            return true;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to save IncidentNote to SQL (SQL {Code}).", error.Number);
            return false;
        }
    }

    public async Task<IReadOnlyList<MaintenanceWindow>?> ReadMaintenanceWindowsAsync(CancellationToken token)
    {
        if (!Configured) return null;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return null;

            await using var cmd = new SqlCommand(
                "SELECT Id, Name, StartUtc, EndUtc, Enabled FROM dbo.MaintenanceWindow ORDER BY StartUtc DESC", connection)
            { CommandTimeout = 5 };
            await using var reader = await cmd.ExecuteReaderAsync(token);
            var list = new List<MaintenanceWindow>();
            while (await reader.ReadAsync(token))
            {
                list.Add(new MaintenanceWindow(
                    reader.GetString(0), reader.GetString(1),
                    new DateTimeOffset(Utc(reader, 2)),
                    new DateTimeOffset(Utc(reader, 3)),
                    reader.GetBoolean(4)));
            }
            return list;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to read MaintenanceWindow from SQL (SQL {Code}).", error.Number);
            return null;
        }
    }

    public async Task<bool> AddMaintenanceWindowAsync(MaintenanceWindow window, CancellationToken token)
    {
        if (!Configured) return false;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return false;

            const string sql = """
                INSERT INTO dbo.MaintenanceWindow (Id, Name, StartUtc, EndUtc, Enabled)
                VALUES (@id, @name, @start, @end, @enabled);
                """;
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 5 };
            cmd.Parameters.Add("@id", SqlDbType.NVarChar, 32).Value = window.Id;
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 120).Value = window.Name;
            cmd.Parameters.Add("@start", SqlDbType.DateTime2).Value = window.StartUtc.UtcDateTime;
            cmd.Parameters.Add("@end", SqlDbType.DateTime2).Value = window.EndUtc.UtcDateTime;
            cmd.Parameters.Add("@enabled", SqlDbType.Bit).Value = window.Enabled;
            await cmd.ExecuteNonQueryAsync(token);
            return true;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to save MaintenanceWindow to SQL (SQL {Code}).", error.Number);
            return false;
        }
    }

    public async Task<bool?> DeleteMaintenanceWindowAsync(string id, CancellationToken token)
    {
        if (!Configured) return null;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return null;

            await using var cmd = new SqlCommand("DELETE FROM dbo.MaintenanceWindow WHERE Id = @id", connection)
            { CommandTimeout = 5 };
            cmd.Parameters.Add("@id", SqlDbType.NVarChar, 32).Value = id;
            var rows = await cmd.ExecuteNonQueryAsync(token);
            return rows > 0;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to delete MaintenanceWindow from SQL (SQL {Code}).", error.Number);
            return null;
        }
    }

    public async Task<IReadOnlyList<RouteProfiles.ProfileAuditEntry>?> ReadProfileAuditAsync(CancellationToken token)
    {
        if (!Configured) return null;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return null;

            await using var cmd = new SqlCommand(
                "SELECT TOP (50) VersionId, SavedAtUtc, Author, Action, ProfileCode, Summary, Revision FROM dbo.ProfileAudit ORDER BY SavedAtUtc DESC", connection)
            { CommandTimeout = 5 };
            await using var reader = await cmd.ExecuteReaderAsync(token);
            var list = new List<RouteProfiles.ProfileAuditEntry>();
            while (await reader.ReadAsync(token))
            {
                list.Add(new RouteProfiles.ProfileAuditEntry(
                    reader.GetString(0), new DateTimeOffset(Utc(reader, 1)),
                    reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), reader.GetString(6)));
            }
            return list;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to read ProfileAudit from SQL (SQL {Code}).", error.Number);
            return null;
        }
    }

    public async Task<bool> SaveProfileAuditAsync(RouteProfiles.ProfileAuditEntry entry, string snapshotJson, CancellationToken token)
    {
        if (!Configured) return false;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return false;

            const string sql = """
                INSERT INTO dbo.ProfileAudit (VersionId, SavedAtUtc, Author, Action, ProfileCode, Summary, Revision, SnapshotJson)
                VALUES (@vid, @at, @author, @action, @code, @summary, @rev, @json);
                """;
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 5 };
            cmd.Parameters.Add("@vid", SqlDbType.NVarChar, 64).Value = entry.VersionId;
            cmd.Parameters.Add("@at", SqlDbType.DateTime2).Value = entry.SavedAtUtc.UtcDateTime;
            cmd.Parameters.Add("@author", SqlDbType.NVarChar, 80).Value = entry.Author;
            cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = entry.Action;
            cmd.Parameters.Add("@code", SqlDbType.NVarChar, 64).Value = entry.ProfileCode;
            cmd.Parameters.Add("@summary", SqlDbType.NVarChar, 300).Value = entry.Summary;
            cmd.Parameters.Add("@rev", SqlDbType.NVarChar, 64).Value = entry.Revision;
            cmd.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = snapshotJson;
            await cmd.ExecuteNonQueryAsync(token);
            return true;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to save ProfileAudit to SQL (SQL {Code}).", error.Number);
            return false;
        }
    }

    public async Task<string?> ReadProfileSnapshotAsync(string versionId, CancellationToken token)
    {
        if (!Configured) return null;
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token);
            if (!await EnsureOperationalTablesAsync(connection, token)) return null;

            await using var cmd = new SqlCommand("SELECT SnapshotJson FROM dbo.ProfileAudit WHERE VersionId = @vid", connection)
            { CommandTimeout = 5 };
            cmd.Parameters.Add("@vid", SqlDbType.NVarChar, 64).Value = versionId;
            var scalar = await cmd.ExecuteScalarAsync(token);
            return scalar is string s ? s : null;
        }
        catch (SqlException error)
        {
            logger.LogWarning("Failed to read ProfileAudit snapshot from SQL (SQL {Code}).", error.Number);
            return null;
        }
    }

    private async Task<IReadOnlyList<T>> ReadAsync<T>(string sql, int limit,
        Func<SqlDataReader, T> map, CancellationToken token, string? key = null, DateTime? since = null, long? incidentId = null, bool openOnly = false)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = 5 };
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = Math.Clamp(limit, 1, 200);
        if (openOnly || incidentId.HasValue)
        {
            cmd.Parameters.Add("@incident", SqlDbType.BigInt).Value = (object?)incidentId ?? DBNull.Value;
            cmd.Parameters.Add("@open", SqlDbType.Bit).Value = openOnly;
        }
        if (key is not null || since.HasValue)
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 160).Value = (object?)key ?? DBNull.Value;
        if (since.HasValue)
            cmd.Parameters.Add("@since", SqlDbType.DateTime2).Value = since.Value;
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
