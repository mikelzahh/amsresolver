using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

internal sealed record NotificationActivation(string SourceId, DateTime SinceUtc);

internal sealed class TestNotificationWorker(
    SqlHistoryStore history, Uri webhook, string? checkKey, string queueDirectory,
    ILogger<TestNotificationWorker> logger, NotificationActivation? activation = null,
    NotificationRegistry? registry = null) : BackgroundService
{
    private static readonly HashSet<string> CriticalRules = new(StringComparer.OrdinalIgnoreCase)
    {
        "M01", "M02", "M03", "M06", "M07"
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Directory.CreateDirectory(queueDirectory);
        using var queueLock = File.Open(Path.Combine(queueDirectory, "queue.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var path = Path.Combine(queueDirectory, "queue.json");
        var destinationLabel = $"{webhook.Scheme}://{webhook.Host}{(webhook.IsDefaultPort ? "" : ":" + webhook.Port)}{webhook.AbsolutePath}";
        var identity = activation is null ? webhook.AbsoluteUri :
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                FormattableString.Invariant($"{webhook.AbsoluteUri}|{activation.SourceId}|{activation.SinceUtc:O}"))));
        var queue = File.Exists(path)
            ? JsonSerializer.Deserialize<QueueState>(File.ReadAllBytes(path))
                ?? throw new InvalidDataException("Notification queue is empty.")
            : new QueueState(identity, checkKey, []);
        if (queue.Webhook != identity || queue.CheckKey != checkKey)
            throw new InvalidOperationException("Use a separate notification queue directory for each webhook and check key.");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var suppressedEventKeys = new HashSet<string>(StringComparer.Ordinal);
        var suppressedDuringWindow = new HashSet<long>();

        while (!stoppingToken.IsCancellationRequested)
        {
            var inMaintenance = registry?.IsInMaintenanceWindow(DateTimeOffset.UtcNow, out _) == true;
            try
            {
                var incidents = activation is null
                    ? await history.TestNotificationIncidentsAsync(checkKey!, stoppingToken)
                    : await history.NotificationIncidentsAsync(activation.SinceUtc, checkKey, stoppingToken);
                var changed = false;
                var reminderMinutes = registry?.ReminderMinutes ?? 30;
                var nowUtc = DateTime.UtcNow;

                foreach (var incident in incidents)
                {
                    if (ShouldSuppressDuringMaintenance(inMaintenance, incident, registry))
                    {
                        if (inMaintenance)
                        {
                            suppressedDuringWindow.Add(incident.Id);
                            suppressedEventKeys.Add($"incident/{incident.Id}/opened");
                            if (incident.ResolvedAt is not null)
                                suppressedEventKeys.Add($"incident/{incident.Id}/resolved");
                        }
                        else if (suppressedDuringWindow.Contains(incident.Id))
                        {
                            suppressedEventKeys.Add($"incident/{incident.Id}/resolved");
                        }
                        continue;
                    }

                    if (activation is null || incident.OpenedAt >= activation.SinceUtc)
                        changed |= Enqueue(queue, incident, "opened", incident.OpenedAt);
                    if (incident.ResolvedAt is { } resolvedAt && (activation is null || resolvedAt >= activation.SinceUtc))
                        changed |= Enqueue(queue, incident, "resolved", resolvedAt);

                    // Periodic reminders every N minutes for open critical incidents (TZ section 5)
                    if (incident.ResolvedAt is null && reminderMinutes > 0 && CriticalRules.Contains(incident.Rule))
                    {
                        var openMinutes = (int)Math.Floor((nowUtc - incident.OpenedAt).TotalMinutes);
                        var slot = openMinutes / reminderMinutes;
                        if (slot >= 1)
                        {
                            var reminderTime = incident.OpenedAt.AddMinutes(slot * reminderMinutes);
                            if (activation is null || reminderTime >= activation.SinceUtc)
                                changed |= Enqueue(queue, incident, $"reminder-{slot}", reminderTime, openMinutes);
                        }
                    }
                }
                if (changed)
                    Save(path, queue);
            }
            catch (SqlException error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Notification source unavailable (SQL {Code}).", error.Number);
            }

            if (!inMaintenance)
            {
                try
                {
                    foreach (var (eventId, entry) in queue.Events.Where(item => !item.Value.Delivered).ToArray())
                    {
                        if (activation is not null && !ReadyToRetry(entry))
                            continue;
                        try { await DeliverAsync(http, path, queue, eventId, entry, stoppingToken); }
                        catch (Exception error) when (activation is not null && !stoppingToken.IsCancellationRequested &&
                            error is HttpRequestException or TaskCanceledException)
                        {
                            logger.LogWarning("Notification delivery failed for {EventId} ({ErrorType}).", eventId, error.GetType().Name);
                            if (IsExhausted(queue.Events[eventId]))
                                logger.LogError("Notification delivery exhausted retries for {EventId}.", eventId);
                        }
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
                    error is HttpRequestException or TaskCanceledException)
                {
                    logger.LogWarning("Notification attempt failed ({ErrorType}).", error.GetType().Name);
                }
            }

            PublishRegistryStatus(destinationLabel, queue, suppressedEventKeys.Count);
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    internal static bool ShouldSuppressDuringMaintenance(
        bool inMaintenance,
        IncidentLog incident,
        NotificationRegistry? registry)
    {
        if (inMaintenance)
            return true;

        if (incident.ResolvedAt is { } resolvedAt &&
            registry?.WasFullyInsideMaintenanceWindow(incident.OpenedAt, resolvedAt) == true)
            return true;

        return false;
    }

    private void PublishRegistryStatus(string destinationLabel, QueueState queue, int suppressedCount)
    {
        if (registry is null) return;
        var all = queue.Events.Values.ToArray();
        var delivered = all.Count(e => e.Delivered);
        var exhausted = all.Count(e => !e.Delivered && IsExhausted(e));
        var pending = all.Length - delivered - exhausted;
        var recent = all
            .OrderByDescending(e => e.Payload.OccurredAt)
            .Take(30)
            .Select(e =>
            {
                var last = e.Attempts?.LastOrDefault();
                return new NotificationEventSummary(
                    e.Payload.EventId,
                    e.Payload.IncidentId,
                    e.Payload.Rule,
                    e.Payload.CheckKey,
                    e.Payload.Transition,
                    e.Payload.OccurredAt,
                    e.Delivered,
                    !e.Delivered && IsExhausted(e),
                    e.Attempts?.Count ?? 0,
                    last?.HttpStatus,
                    last?.Outcome,
                    last?.FinishedAt ?? last?.StartedAt);
            })
            .ToArray();

        registry.UpdateDestination(new NotificationDestinationStatus(
            destinationLabel,
            checkKey,
            all.Length,
            delivered,
            pending,
            exhausted,
            suppressedCount,
            DateTimeOffset.UtcNow,
            recent));
    }

    private static bool IsExhausted(QueueEntry entry) =>
        entry.Attempts is { Count: >= 4 } attempts && attempts[^1].FinishedAt is not null;

    private static bool ReadyToRetry(QueueEntry entry)
    {
        if (entry.Attempts is not { Count: > 0 } attempts)
            return true;
        if (IsExhausted(entry))
            return false;
        // A crash before acknowledgment can leave an attempt without an outcome.
        var minutes = attempts.Count switch { 1 => 1, 2 => 5, _ => 15 };
        return DateTimeOffset.UtcNow >= (attempts[^1].FinishedAt ?? attempts[^1].StartedAt).AddMinutes(minutes);
    }

    private async Task DeliverAsync(HttpClient http, string path, QueueState queue, string eventId,
        QueueEntry entry, CancellationToken token)
    {
        var attempts = entry.Attempts ?? [];
        var attempt = new DeliveryAttempt(attempts.Count + 1, DateTimeOffset.UtcNow, null, null, null);
        attempts.Add(attempt);
        queue.Events[eventId] = entry with { Attempts = attempts };
        Save(path, queue);

        int? status = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, webhook) { Content = JsonContent.Create(entry.Payload) };
            request.Headers.Add("Idempotency-Key", eventId);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            status = (int)response.StatusCode;
            response.EnsureSuccessStatusCode();
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or TaskCanceledException)
        {
            attempts[^1] = attempt with
            {
                FinishedAt = DateTimeOffset.UtcNow,
                HttpStatus = status,
                Outcome = status.HasValue ? "http-error" : error is TaskCanceledException ? "timeout" : "transport-error"
            };
            Save(path, queue);
            throw;
        }

        attempts[^1] = attempt with { FinishedAt = DateTimeOffset.UtcNow, HttpStatus = status, Outcome = "delivered" };
        queue.Events[eventId] = entry with { Attempts = attempts, Delivered = true };
        Save(path, queue);
    }

    private bool Enqueue(QueueState queue, IncidentLog incident, string transition, DateTime occurredAt, int? durationMinutes = null)
    {
        var id = FormattableString.Invariant($"incident/{incident.Id}/{transition}");
        if (activation is not null) id = $"{activation.SourceId}/{id}";
        return queue.Events.TryAdd(id, new QueueEntry(
            new Notification(id, incident.Id, incident.CheckKey, incident.Rule, transition, occurredAt, durationMinutes), false));
    }

    private static void Save(string path, QueueState queue)
    {
        var temporary = path + ".tmp";
        using (var file = File.Create(temporary))
        {
            JsonSerializer.Serialize(file, queue);
            file.Flush(flushToDisk: true);
        }
        for (var retries = 0; ; retries++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                break;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && retries < 5 &&
                error is IOException or UnauthorizedAccessException)
            {
                // A concurrent audit reader can temporarily prevent replacement on Windows.
                Thread.Sleep(40);
            }
        }
    }

    private sealed record QueueState(string Webhook, string? CheckKey, Dictionary<string, QueueEntry> Events);
    private sealed record QueueEntry(Notification Payload, bool Delivered, List<DeliveryAttempt>? Attempts = null);
    private sealed record DeliveryAttempt(int Number, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
        int? HttpStatus, string? Outcome);
    private sealed record Notification(string EventId, long IncidentId, string CheckKey, string Rule,
        string Transition, DateTime OccurredAt, int? DurationMinutes = null);
}
