using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

public sealed class MonitoringOptions
{
    public int PollSeconds { get; set; } = 120;
    public int QueryTimeoutSeconds { get; set; } = 20;
    public string[] ChannelIds { get; set; } = [];
    public Dictionary<string, string> Directions { get; set; } = new();

    public bool IncludesChannel(string channel) => ChannelIds.Length == 0 ||
        ChannelIds.Any(id => SameChannel(id.Trim(), channel));

    public static bool SameChannel(string left, string right) =>
        string.Equals(left.Replace('-', '_'), right.Replace('-', '_'), StringComparison.OrdinalIgnoreCase);
}

public sealed record ChannelMetrics(string ChannelId, bool InCatalog, bool? IsDisabled,
    bool ConfigurationConflict, string? Direction, string? DirectionSource, bool HasFilter, long Packages, long Launched, long Completed,
    long PackageErrors, long IntakeErrors, DateTime? LastPackageAt);

public sealed record ChannelSnapshot(DateTimeOffset CapturedAt, long DurationMs,
    IReadOnlyList<ChannelMetrics> Channels, long UnmappedIntakeErrors);

public sealed record PollState(ChannelSnapshot? Snapshot, DateTimeOffset? LastAttempt,
    int ConsecutiveFailures, string? Error);

public sealed class MonitorState
{
    private PollState current = new(null, null, 0, null);

    public PollState Read() => Volatile.Read(ref current);
    public void Succeeded(ChannelSnapshot snapshot) =>
        Volatile.Write(ref current, new(snapshot, snapshot.CapturedAt, 0, null));
    public void Failed(DateTimeOffset now, string error)
    {
        var before = Read();
        Volatile.Write(ref current, new(before.Snapshot, now, before.ConsecutiveFailures + 1, error));
    }
}

public sealed class MonitorWorker(
    SqlMonitorSource source, MonitorState state, IOptions<MonitoringOptions> options,
    SqlHistoryStore history, ILogger<MonitorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var snapshot = await source.ReadAsync(options.Value, stoppingToken);
                state.Succeeded(snapshot);
                await history.RecordAsync(new("sql-source", "M01", true), stoppingToken);
                await history.RecordAsync(new("journal", "M09", true), stoppingToken);
                logger.LogInformation("SQL poll loaded {Channels} channels in {Duration} ms",
                    snapshot.Channels.Count, snapshot.DurationMs);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (SourceConnectionException error)
            {
                var message = $"Ошибка подключения к SQL Server ({error.SqlNumber}).";
                state.Failed(DateTimeOffset.UtcNow, message);
                logger.LogWarning("{Message}", message);
                await history.RecordAsync(new("sql-source", "M01", false, message), stoppingToken);
            }
            catch (Exception error)
            {
                var message = error is SqlException sql
                    ? $"Ошибка SQL-проверки журнала ({sql.Number})."
                    : "Ошибка обработки результата проверки журнала.";
                state.Failed(DateTimeOffset.UtcNow, message);
                logger.LogWarning("{Message}", message);
                await history.RecordAsync(new("sql-source", "M01", true), stoppingToken);
                await history.RecordAsync(new("journal", "M09", false, message), stoppingToken);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(options.Value.PollSeconds), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
