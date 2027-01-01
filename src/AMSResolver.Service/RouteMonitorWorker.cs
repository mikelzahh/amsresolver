using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal sealed class RouteMonitorWorker(RouteProfiles profiles, SqlPilotSource source,
    IOptions<MonitoringOptions> options, SqlHistoryStore history, SqlTelemetry telemetry, ILogger<RouteMonitorWorker> logger)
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
                    await ObserveRunsAsync(route, runCheck, $"run/{code}", "M05", settings.QueryTimeoutSeconds,
                        run => run.Completed ? $"Запуск {run.Id} завершён; длительность: {run.AgeSeconds} с."
                            : $"Запуск {run.Id} не завершён; длительность: {run.AgeSeconds} с; порог: {runCheck.ThresholdMinutes} мин.",
                        stoppingToken);
                if (route.ScheduleCheck is { } schedule && history.Configured)
                    await ObserveRunsAsync(route, schedule, $"schedule/{code}", "M04", settings.QueryTimeoutSeconds,
                        slot => slot.Completed ? $"Плановый запуск {slot.Id} начался; задержка: {slot.AgeSeconds} с."
                            : $"Пропущен плановый запуск {slot.Id}; ожидание: {slot.AgeSeconds} с; допуск: {schedule.ThresholdMinutes} мин.",
                        stoppingToken);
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

    private Task ObserveRunsAsync(RouteProfile route, RouteRunCheck check, string key, string rule,
        int timeout, Func<RunObservation, string> describe, CancellationToken token) =>
        ObserveAsync(key, rule, async () =>
        {
            var open = await history.OpenRunIdsAsync(key + "/", rule, token);
            return await source.ReadRunsAsync(route, check, open, timeout, token);
        }, async runs =>
        {
            foreach (var run in runs)
                await history.RecordAsync(new($"{key}/{run.Id}", rule, run.Completed, describe(run)), token);
        }, token);

    private Task ObserveAsync(string key, string rule, Func<Task<string?>> read, CancellationToken token) =>
        ObserveAsync(key, rule, read,
            failure => history.RecordAsync(new(key, rule, failure is null, failure), token), token);

    private async Task ObserveAsync<T>(string key, string rule, Func<Task<T>> read,
        Func<T, Task> record, CancellationToken token)
    {
        T result;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            result = await read();
            telemetry.Record(key, watch.ElapsedMilliseconds);
        }
        catch (SourceConnectionException error)
        {
            telemetry.Record(key, watch.ElapsedMilliseconds, $"SQL {error.SqlNumber}");
            logger.LogWarning("{Rule} source connection failed for {CheckKey}: SQL {Code}", rule, key, error.SqlNumber);
            return;
        }
        catch (Exception error) when (error is SqlException or InvalidCastException or IndexOutOfRangeException or InvalidOperationException)
        {
            var detail = error is SqlException sql
                ? $"Ошибка SQL-проверки {rule} ({sql.Number})."
                : $"Некорректная структура результата проверки {rule}.";
            telemetry.Record(key, watch.ElapsedMilliseconds, detail);
            await history.RecordAsync(new($"{key}/check", "M09", false, detail), token);
            return;
        }

        await history.RecordAsync(new($"{key}/check", "M09", true), token);
        await record(result);
    }
}
