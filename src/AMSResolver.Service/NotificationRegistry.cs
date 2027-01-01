using System.Collections.Concurrent;
using System.Text.Json;

namespace AMSResolver.Service;

public sealed record MaintenanceWindow(
    string Id,
    string Name,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    bool Enabled = true);

public sealed record NotificationEventSummary(
    string EventId,
    long IncidentId,
    string Rule,
    string CheckKey,
    string Transition,
    DateTime OccurredAt,
    bool Delivered,
    bool Exhausted,
    int Attempts,
    int? LastHttpStatus,
    string? LastOutcome,
    DateTimeOffset? LastAttemptAt);

public sealed record NotificationDestinationStatus(
    string Destination,
    string? CheckKey,
    int TotalEvents,
    int DeliveredCount,
    int PendingCount,
    int ExhaustedCount,
    int SuppressedCount,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<NotificationEventSummary> RecentEvents);

public sealed class NotificationRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string windowsPath;
    private readonly object windowsGate = new();
    private readonly ConcurrentDictionary<string, NotificationDestinationStatus> destinations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MaintenanceWindow> configuredWindows;
    private readonly SqlHistoryStore? historyStore;
    private List<MaintenanceWindow> dynamicWindows;

    public int ReminderMinutes { get; }

    public NotificationRegistry(
        string storageDirectory,
        int reminderMinutes,
        IEnumerable<MaintenanceWindow>? initialConfigured = null,
        SqlHistoryStore? historyStore = null)
    {
        ReminderMinutes = Math.Clamp(reminderMinutes, 0, 1440);
        Directory.CreateDirectory(storageDirectory);
        windowsPath = Path.Combine(storageDirectory, "maintenance-windows.json");
        configuredWindows = initialConfigured?.ToList() ?? [];
        this.historyStore = historyStore;
        dynamicWindows = LoadDynamicWindows();
    }

    public bool IsInMaintenanceWindow(DateTimeOffset utcNow, out MaintenanceWindow? active)
    {
        foreach (var w in GetAllWindows())
        {
            if (w.Enabled && utcNow >= w.StartUtc && utcNow < w.EndUtc)
            {
                active = w;
                return true;
            }
        }
        active = null;
        return false;
    }

    public bool WasFullyInsideMaintenanceWindow(DateTime openedAtUtc, DateTime resolvedAtUtc)
    {
        var opened = new DateTimeOffset(DateTime.SpecifyKind(openedAtUtc, DateTimeKind.Utc));
        var resolved = new DateTimeOffset(DateTime.SpecifyKind(resolvedAtUtc, DateTimeKind.Utc));
        foreach (var w in GetAllWindows())
        {
            if (w.Enabled && opened >= w.StartUtc && resolved <= w.EndUtc)
                return true;
        }
        return false;
    }

    public IReadOnlyList<MaintenanceWindow> GetAllWindows()
    {
        if (historyStore is { Configured: true })
        {
            try
            {
                var sqlWindows = historyStore.ReadMaintenanceWindowsAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (sqlWindows is not null)
                    return [.. configuredWindows, .. sqlWindows.OrderByDescending(w => w.StartUtc)];
            }
            catch
            {
                // Fallback to local JSON file
            }
        }

        lock (windowsGate)
        {
            return [.. configuredWindows, .. dynamicWindows.OrderByDescending(w => w.StartUtc)];
        }
    }

    public MaintenanceWindow AddWindow(string name, DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
            throw new InvalidDataException("Укажите название окна обслуживания (до 120 символов).");
        if (endUtc <= startUtc)
            throw new InvalidDataException("Время окончания должно быть позже времени начала.");
        if ((endUtc - startUtc).TotalDays > 30)
            throw new InvalidDataException("Длительность окна обслуживания не может превышать 30 дней.");

        var window = new MaintenanceWindow(
            Guid.NewGuid().ToString("N")[..12],
            name.Trim(),
            startUtc.ToUniversalTime(),
            endUtc.ToUniversalTime(),
            true);

        if (historyStore is { Configured: true })
        {
            var savedToSql = historyStore.AddMaintenanceWindowAsync(window, CancellationToken.None).GetAwaiter().GetResult();
            if (savedToSql)
                return window;
        }

        lock (windowsGate)
        {
            dynamicWindows.Add(window);
            SaveDynamicWindows();
        }
        return window;
    }

    public bool RemoveWindow(string id)
    {
        if (historyStore is { Configured: true })
        {
            var deletedFromSql = historyStore.DeleteMaintenanceWindowAsync(id, CancellationToken.None).GetAwaiter().GetResult();
            if (deletedFromSql.HasValue)
                return deletedFromSql.Value;
        }

        lock (windowsGate)
        {
            var removed = dynamicWindows.RemoveAll(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
                SaveDynamicWindows();
            return removed;
        }
    }

    public void UpdateDestination(NotificationDestinationStatus status)
    {
        destinations[status.Destination] = status;
    }

    public object ReadSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var inWindow = IsInMaintenanceWindow(now, out var activeWindow);
        var list = destinations.Values.OrderBy(d => d.Destination, StringComparer.OrdinalIgnoreCase).ToArray();
        return new
        {
            configured = list.Length > 0,
            inMaintenanceWindow = inWindow,
            activeWindow,
            reminderMinutes = ReminderMinutes,
            maintenanceWindows = GetAllWindows(),
            deliveredCount = list.Sum(d => d.DeliveredCount),
            pendingCount = list.Sum(d => d.PendingCount),
            failedCount = list.Sum(d => d.ExhaustedCount),
            suppressedCount = list.Sum(d => d.SuppressedCount),
            destinations = list
        };
    }

    private List<MaintenanceWindow> LoadDynamicWindows()
    {
        try
        {
            if (!File.Exists(windowsPath))
                return [];
            return JsonSerializer.Deserialize<List<MaintenanceWindow>>(File.ReadAllText(windowsPath), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveDynamicWindows()
    {
        var temp = windowsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(dynamicWindows, JsonOptions));
        File.Move(temp, windowsPath, overwrite: true);
    }
}
