using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

internal sealed class TestNotificationWorker(
    SqlHistoryStore history, Uri webhook, string checkKey, string queueDirectory,
    ILogger<TestNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Directory.CreateDirectory(queueDirectory);
        using var queueLock = File.Open(Path.Combine(queueDirectory, "queue.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var path = Path.Combine(queueDirectory, "queue.json");
        var queue = File.Exists(path)
            ? JsonSerializer.Deserialize<QueueState>(File.ReadAllBytes(path))
                ?? throw new InvalidDataException("Notification queue is empty.")
            : new QueueState(webhook.AbsoluteUri, checkKey, []);
        if (queue.Webhook != webhook.AbsoluteUri || queue.CheckKey != checkKey)
            throw new InvalidOperationException("Use a separate notification queue directory for each webhook and check key.");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var incidents = await history.TestNotificationIncidentsAsync(checkKey, stoppingToken);
                var changed = false;
                foreach (var incident in incidents)
                {
                    changed |= Enqueue(queue, incident, "opened", incident.OpenedAt);
                    if (incident.ResolvedAt is { } resolvedAt)
                        changed |= Enqueue(queue, incident, "resolved", resolvedAt);
                }
                if (changed)
                    Save(path, queue);
            }
            catch (SqlException error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Test notification source unavailable (SQL {Code}).", error.Number);
            }

            try
            {
                foreach (var (eventId, entry) in queue.Events.Where(item => !item.Value.Delivered).ToArray())
                {
                    using var response = await http.PostAsJsonAsync(webhook, entry.Payload, stoppingToken);
                    response.EnsureSuccessStatusCode();
                    queue.Events[eventId] = entry with { Delivered = true };
                    Save(path, queue);
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
                error is HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning("Test notification attempt failed ({ErrorType}).", error.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private static bool Enqueue(QueueState queue, IncidentLog incident, string transition, DateTime occurredAt)
    {
        var id = FormattableString.Invariant($"incident/{incident.Id}/{transition}");
        return queue.Events.TryAdd(id, new QueueEntry(
            new Notification(id, incident.Id, incident.CheckKey, incident.Rule, transition, occurredAt), false));
    }

    private static void Save(string path, QueueState queue)
    {
        var temporary = path + ".tmp";
        using (var file = File.Create(temporary))
        {
            JsonSerializer.Serialize(file, queue);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record QueueState(string Webhook, string CheckKey, Dictionary<string, QueueEntry> Events);
    private sealed record QueueEntry(Notification Payload, bool Delivered);
    private sealed record Notification(string EventId, long IncidentId, string CheckKey, string Rule,
        string Transition, DateTime OccurredAt);
}
