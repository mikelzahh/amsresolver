using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal sealed class QueueMonitorWorker(RouteProfiles profiles, SqlPilotSource source,
    IOptions<MonitoringOptions> options, SqlHistoryStore history, ILogger<QueueMonitorWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var settings = options.Value;
            foreach (var route in profiles.Read().Routes.Values)
            {
                if (route.QueueCheck is null || !settings.IncludesChannel(route.ChannelId))
                    continue;

                var key = $"queue/{route.Code.ToUpperInvariant()}";
                OverdueQueue result;
                try
                {
                    result = await source.ReadQueueAsync(route, settings.QueryTimeoutSeconds, stoppingToken);
                }
                catch (SourceConnectionException error)
                {
                    logger.LogWarning("M07 source connection failed for {Route}: SQL {Code}", route.Code, error.SqlNumber);
                    continue;
                }
                catch (Exception error) when (error is SqlException or InvalidCastException or IndexOutOfRangeException or InvalidOperationException)
                {
                    var detail = error is SqlException sql
                        ? $"Ошибка SQL-проверки очереди ({sql.Number})."
                        : "Некорректная структура результата проверки очереди.";
                    await history.RecordAsync(new($"{key}/check", "M09", false, detail), stoppingToken);
                    continue;
                }

                await history.RecordAsync(new($"{key}/check", "M09", true), stoppingToken);
                var description = result.Count == 0 ? null
                    : $"Просрочено: {result.Count}; порог: {result.ThresholdMinutes} мин; возраст старейшей: {result.OldestAgeSeconds} с.";
                await history.RecordAsync(new(key, "M07", result.Count == 0, description), stoppingToken);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.Value.PollSeconds), stoppingToken);
        }
    }
}
