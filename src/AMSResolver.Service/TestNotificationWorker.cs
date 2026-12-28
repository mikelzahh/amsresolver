using System.Net.Http.Json;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

internal sealed class TestNotificationWorker(
    SqlHistoryStore history, Uri webhook, string checkKey, ILogger<TestNotificationWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var delivered = new HashSet<(long Id, string Event)>();
        await SendLoopAsync(http, delivered, stoppingToken);
    }

    private async Task SendLoopAsync(HttpClient http, HashSet<(long Id, string Event)> delivered,
        CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var incidents = await history.TestNotificationIncidentsAsync(checkKey, token);
                foreach (var incident in incidents.Reverse())
                {
                    await SendAsync(incident, "opened", incident.OpenedAt);
                    if (incident.ResolvedAt is { } resolvedAt)
                        await SendAsync(incident, "resolved", resolvedAt);
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is SqlException or HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning("Test notification attempt failed ({ErrorType}).", error.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }

        async Task SendAsync(IncidentLog incident, string eventName, DateTime occurredAt)
        {
            var eventKey = (incident.Id, eventName);
            if (delivered.Contains(eventKey))
                return;
            using var response = await http.PostAsJsonAsync(webhook, new
            {
                eventId = $"incident/{incident.Id}/{eventName}",
                incidentId = incident.Id,
                incident.CheckKey,
                incident.Rule,
                transition = eventName,
                occurredAt
            }, token);
            response.EnsureSuccessStatusCode();
            delivered.Add(eventKey);
        }
    }
}
