using System.Reflection;

namespace AMSResolver.Service;

public interface IMonitorSource
{
    Task<ChannelSnapshot> ReadAsync(MonitoringOptions options, CancellationToken token);
}

public interface IHistoryStore
{
    bool Configured { get; }
    string? LastWriteError { get; }
    Task RecordAsync(HistoryCheck check, CancellationToken token);
    Task<IReadOnlyList<PollLog>> PollsAsync(int limit, CancellationToken token);
    Task<IReadOnlyList<IncidentLog>> IncidentsAsync(int limit, CancellationToken token, bool openOnly = false, long? id = null);
    Task<int?> OpenIncidentCountAsync(CancellationToken token);
}

public static class BuildInfo
{
    public static readonly DateTimeOffset StartedAtUtc = DateTimeOffset.UtcNow;
    public static readonly string Version;
    public static readonly string? Commit;

    static BuildInfo()
    {
        var asm = typeof(BuildInfo).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var parts = info.Split('+', 2);
            Version = parts[0];
            Commit = parts.Length > 1 && parts[1].Length >= 7 ? parts[1][..Math.Min(12, parts[1].Length)] : null;
        }
        else
        {
            Version = asm.GetName().Version?.ToString(3) ?? "0.5.0";
        }
    }
}
