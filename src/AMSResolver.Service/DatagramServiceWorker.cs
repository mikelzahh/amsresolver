using System.ComponentModel;
using System.ServiceProcess;

namespace AMSResolver.Service;

public sealed record DatagramServiceStatus(string? ServiceName, string State, DateTimeOffset? CheckedAt);

public sealed class DatagramServiceState
{
    private DatagramServiceStatus status = new(null, "unconfigured", null);

    public DatagramServiceStatus Read() => Volatile.Read(ref status);

    public void Set(DatagramServiceStatus result) => Volatile.Write(ref status, result);
}

public sealed class DatagramServiceWorker(string serviceName, int intervalSeconds, DatagramServiceState state,
    SqlHistoryStore history, ILogger<DatagramServiceWorker> logger, int activityTimeoutSeconds = 0) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var activity = activityTimeoutSeconds > 0
            ? new DatagramActivity(TimeSpan.FromSeconds(activityTimeoutSeconds), TimeProvider.System) : null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var result = Observe();
            state.Set(result);
            if (result.State is "running" or "stopped")
            {
                var stopped = result.State == "stopped";
                await history.RecordAsync(new($"datagram-service/{serviceName.ToUpperInvariant()}",
                    "M02", !stopped, stopped ? "Windows-служба Datagram остановлена." : null), stoppingToken);
            }

            if (activity is not null && OperatingSystem.IsWindows())
            {
                var running = result.State == "running";
                var marker = running ? new DatagramSnapshot(@"Global\Datagram_Snapshot").ReadMarker() : null;
                if (activity.Observe(running, marker) is { } active)
                    await history.RecordAsync(new($"datagram-activity/{serviceName.ToUpperInvariant()}",
                        "M03", active, active ? null : "Метка 000 Datagram_Snapshot перестала обновляться."), stoppingToken);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private DatagramServiceStatus Observe()
    {
        var checkedAt = DateTimeOffset.UtcNow;
        if (!OperatingSystem.IsWindows())
            return new(serviceName, "unknown", checkedAt);

        try
        {
            using var controller = new ServiceController(serviceName);
            var status = controller.Status switch
            {
                ServiceControllerStatus.Running => "running",
                ServiceControllerStatus.Stopped => "stopped",
                _ => "transition"
            };
            return new(serviceName, status, checkedAt);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            logger.LogWarning("Cannot read Windows service status ({ErrorType}).", error.GetType().Name);
            return new(serviceName, "unknown", checkedAt);
        }
    }
}
