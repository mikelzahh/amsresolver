using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal sealed class RouteMonitorWorker(RouteProfiles profiles, SqlPilotSource source,
    IOptions<MonitoringOptions> options, SqlHistoryStore history, ILogger<RouteMonitorWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var settings = options.Value;
            foreach (var route in profiles.Read().Routes.Values)
            {
                if (!settings.IncludesChannel(route.ChannelId))
                    continue;

                var code = route.Code.ToUpperInvariant();
                if (route.RunCheck is { } runCheck && history.Configured)
                {
                    var prefix = $"run/{code}/";
                    await ObserveAsync($"run/{code}", "M05", async () =>
                    {
                        var open = await history.OpenRunIdsAsync(prefix, stoppingToken);
                        return await source.ReadRunsAsync(route, open, settings.QueryTimeoutSeconds, stoppingToken);
                    }, async runs =>
                    {
                        foreach (var run in runs)
                        {
                            var detail = run.Completed ? $"Запуск {run.Id} завершён; длительность: {run.AgeSeconds} с."
                                : $"Запуск {run.Id} не завершён; длительность: {run.AgeSeconds} с; порог: {runCheck.ThresholdMinutes} мин.";
                            await history.RecordAsync(new(prefix + run.Id, "M05", run.Completed, detail), stoppingToken);
                        }
                    }, stoppingToken);
                }
                if (route.QueueCheck is not null)
                    await ObserveAsync($"queue/{code}", "M07", async () =>
                    {
                        var result = await source.ReadQueueAsync(route, settings.QueryTimeoutSeconds, stoppingToken);
                        return result.Count == 0 ? null
                            : $"Просрочено: {result.Count}; порог: {result.ThresholdMinutes} мин; возраст старейшей: {result.OldestAgeSeconds} с.";
                    }, stoppingToken);
                if (route.FinalErrorSql is not null)
                    await ObserveAsync($"final-error/{code}", "M06",
                        () => source.ReadFinalErrorAsync(route, settings.QueryTimeoutSeconds, stoppingToken), stoppingToken);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.Value.PollSeconds), stoppingToken);
        }
    }

    private Task ObserveAsync(string key, string rule, Func<Task<string?>> read, CancellationToken token) =>
        ObserveAsync(key, rule, read,
            failure => history.RecordAsync(new(key, rule, failure is null, failure), token), token);

    private async Task ObserveAsync<T>(string key, string rule, Func<Task<T>> read,
        Func<T, Task> record, CancellationToken token)
    {
        T result;
        try
        {
            result = await read();
        }
        catch (SourceConnectionException error)
        {
            logger.LogWarning("{Rule} source connection failed for {CheckKey}: SQL {Code}", rule, key, error.SqlNumber);
            return;
        }
        catch (Exception error) when (error is SqlException or InvalidCastException or IndexOutOfRangeException or InvalidOperationException)
        {
            var detail = error is SqlException sql
                ? $"Ошибка SQL-проверки {rule} ({sql.Number})."
                : $"Некорректная структура результата проверки {rule}.";
            await history.RecordAsync(new($"{key}/check", "M09", false, detail), token);
            return;
        }

        await history.RecordAsync(new($"{key}/check", "M09", true), token);
        await record(result);
    }
}
