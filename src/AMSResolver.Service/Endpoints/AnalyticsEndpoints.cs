using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal static class AnalyticsEndpoints
{
    public static WebApplication MapAnalyticsEndpoints(this WebApplication app, ServiceFeatures features)
    {
        app.MapGet("/api/analytics/error-clusters", async (int? days, string? month, string? from, string? to,
            bool? refresh, SqlAnalyticsSource source, AnalyticsCache cache, IOptions<MonitoringOptions> options, CancellationToken token) =>
        {
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "Чтение источника отключено." }, statusCode: 503);
            if (!JournalPeriod.TryCreate(month,days,from,to,out var period))
                return Results.BadRequest(new { error = "Проверьте границы периода." });
            try
            {
                var result = await cache.GetOrCreateAsync($"clusters:{period.Start:yyyyMMdd}:{period.End:yyyyMMdd}:{days}",
                    TimeSpan.FromMinutes(2), async () => new
                    {
                        errorClusters = await source.ReadClustersAsync(period,options.Value.QueryTimeoutSeconds,token),
                        capturedAt = DateTimeOffset.UtcNow
                    }, refresh == true, token);
                return Results.Ok(result);
            }
            catch (Exception e) when (e is SqlException or SourceConnectionException)
            {
                return Results.Json(new { error = "Не удалось получить причины ошибок из SQL Server." }, statusCode: 503);
            }
        });

        app.MapGet("/api/analytics/overview", async (int? days, string? month, bool? refresh, MonitorState state, SqlAnalyticsSource source,
            SqlTelemetry telemetry, AnalyticsCache cache, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Аналитика источника недоступна." }, statusCode: 503);
            if (!EndpointHelpers.TryParseMonth(month, out var monthStart, out var monthEnd))
                return Results.BadRequest(new { error = "Укажите месяц в формате ГГГГ-ММ." });

            var window = Math.Clamp(days ?? 7, 1, 30);
            var cacheKey = $"overview:{window}:{monthStart?.ToString("yyyy-MM") ?? ""}";
            try
            {
                var result = await cache.GetOrCreateAsync(cacheKey, TimeSpan.FromMinutes(2),
                    () => telemetry.MeasureAsync("analytics/overview",
                        () => source.ReadOverviewAsync(state.Read().Snapshot, window, options.Value.QueryTimeoutSeconds, token, monthStart, monthEnd)),
                    refresh == true, token);
                return Results.Ok(result);
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Аналитика недоступна (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapGet("/api/analytics/telemetry", (SqlTelemetry telemetry, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(telemetry.Read());
        });

        app.MapGet("/api/analytics/sla", async (int? days, MonitorState state, IHistoryStore history,
            ResolvedErrorsStore resolvedStore, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var windowDays = Math.Clamp(days ?? 30, 1, 90);
            var cutoffUtc = DateTime.UtcNow.AddDays(-windowDays);
            var manual = resolvedStore.StorageError is null
                ? resolvedStore.ReadAll()
                : new Dictionary<string, ResolvedErrorRecord>();

            var poll = state.Read();
            var channels = poll.Snapshot?.Channels.Select(ch => Journal.Project(ch, manual)).ToArray() ?? [];
            var activeChannels = channels.Where(c => c.IsDisabled != true).ToArray();
            var healthyChannels = activeChannels.Count(c => c.HealthStatus == ChannelHealth.Ok);
            double? channelHealthPercent = activeChannels.Length > 0
                ? Math.Round(100.0 * healthyChannels / activeChannels.Length, 1)
                : null;

            double? pollAvailabilityPercent = null;
            int? incidentsTotal = null;
            int? incidentsOpen = null;
            int? incidentsResolved = null;
            int? mttrMinutes = null;
            int? longestOpenMinutes = null;

            if (history.Configured)
            {
                try
                {
                    var polls = await history.PollsAsync(200, token);
                    var windowPolls = polls.Where(p => p.ObservedAt >= cutoffUtc).ToArray();
                    if (windowPolls.Length > 0)
                    {
                        var succeeded = windowPolls.Count(p => p.Succeeded);
                        pollAvailabilityPercent = Math.Round(100.0 * succeeded / windowPolls.Length, 2);
                    }

                    var incidents = await history.IncidentsAsync(200, token);
                    var windowIncidents = incidents
                        .Where(i => i.OpenedAt >= cutoffUtc || i.ResolvedAt is null || i.ResolvedAt >= cutoffUtc)
                        .ToArray();
                    incidentsTotal = windowIncidents.Length;
                    var openList = windowIncidents.Where(i => i.ResolvedAt is null).ToArray();
                    var resolvedList = windowIncidents
                        .Where(i => i.ResolvedAt is not null && i.ResolvedAt.Value >= i.OpenedAt)
                        .ToArray();
                    incidentsOpen = openList.Length;
                    incidentsResolved = resolvedList.Length;
                    if (resolvedList.Length > 0)
                    {
                        var avgMin = resolvedList.Average(i => (i.ResolvedAt!.Value - i.OpenedAt).TotalMinutes);
                        mttrMinutes = (int)Math.Round(Math.Max(0, avgMin));
                    }
                    if (openList.Length > 0)
                    {
                        var maxOpenMin = openList.Max(i => (DateTime.UtcNow - i.OpenedAt).TotalMinutes);
                        longestOpenMinutes = (int)Math.Round(Math.Max(0, maxOpenMin));
                    }
                }
                catch (SqlException)
                {
                    // History store temporarily unavailable — still return live channel SLA
                }
            }

            var topProblemChannels = channels
                .Where(c => c.RecentPackageErrors > 0 || c.RecentIntakeErrors > 0 || c.PendingPackages > 0)
                .OrderByDescending(c => c.RecentPackageErrors + c.RecentIntakeErrors)
                .ThenByDescending(c => c.PendingPackages)
                .Take(5)
                .Select(c => new
                {
                    c.ChannelId,
                    UnresolvedPackageErrors = c.RecentPackageErrors,
                    UnresolvedIntakeErrors = c.RecentIntakeErrors,
                    c.PendingPackages,
                    c.HealthLabel
                })
                .ToArray();

            var manualInWindow = manual.Values.Count(r => r.ResolvedAtUtc.UtcDateTime >= cutoffUtc);

            return Results.Ok(new
            {
                days = windowDays,
                capturedAt = DateTimeOffset.UtcNow,
                historyAvailable = history.Configured && pollAvailabilityPercent is not null,
                activeChannelsCount = activeChannels.Length,
                healthyChannelsCount = healthyChannels,
                channelHealthPercent,
                pollAvailabilityPercent,
                incidentsTotal,
                incidentsOpen,
                incidentsResolved,
                mttrMinutes,
                longestOpenMinutes,
                manuallyResolvedCount = manualInWindow,
                topProblemChannels
            });
        });

        app.MapGet("/api/analytics/channel-diagnosis", async (string channel, int? days, bool? refresh, MonitorState state,
            SqlChannelDiagnosis diagnosis, SqlTelemetry telemetry, AnalyticsCache cache, IOptions<MonitoringOptions> options,
            HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Диагностика канала недоступна." }, statusCode: 503);
            if (EndpointHelpers.ValidateChannelInCatalog(state, channel) is { } channelError)
                return channelError;

            var window = Math.Clamp(days ?? 30, 1, 30);
            var isOutgoing = state.Read().Snapshot?.Channels.Any(c =>
                EndpointHelpers.SameChannel(c.ChannelId, channel) && c.Direction == "outgoing") == true;
            var cacheKey = $"diagnosis:{channel.Trim().ToUpperInvariant()}:{window}";
            try
            {
                var result = await cache.GetOrCreateAsync(cacheKey, TimeSpan.FromMinutes(2),
                    () => telemetry.MeasureAsync("analytics/diagnosis",
                        () => diagnosis.DiagnoseAsync(channel, isOutgoing, window, options.Value.QueryTimeoutSeconds, token)),
                    refresh == true, token);
                return Results.Ok(result);
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Диагностика канала недоступна (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapGet("/api/analytics/monthly-coverage", async (string? month, bool? refresh, SqlMonthlyCoverage coverage, MonitorState state,
            SqlTelemetry telemetry, AnalyticsCache cache, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Расчёт полноты недоступен." }, statusCode: 503);
            if (!EndpointHelpers.TryParseMonth(month, out var monthStart, out var monthEnd))
                return Results.BadRequest(new { error = "Укажите месяц в формате ГГГГ-ММ." });
            var now = state.Read().Snapshot?.SqlNow?.DateTime ?? DateTime.Today;
            var start = monthStart ?? new DateTime(now.Year, now.Month, 1);
            var end = monthEnd ?? start.AddMonths(1);
            var cacheKey = $"monthly-coverage:{start:yyyy-MM}";
            try
            {
                var result = await cache.GetOrCreateAsync(cacheKey, TimeSpan.FromMinutes(3),
                    () => telemetry.MeasureAsync("analytics/monthly-coverage",
                        () => coverage.ReadMonthlyAsync(start, end, options.Value.QueryTimeoutSeconds, token)),
                    refresh == true, token);
                return Results.Ok(result);
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Расчёт полноты недоступен (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapGet("/api/analytics/monthly-missing", async (string key, string? month, bool? refresh, SqlMonthlyCoverage coverage, MonitorState state,
            SqlTelemetry telemetry, AnalyticsCache cache, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Разбор причин недоступен." }, statusCode: 503);
            if (!EndpointHelpers.TryParseMonth(month, out var monthStart, out var monthEnd))
                return Results.BadRequest(new { error = "Укажите месяц в формате ГГГГ-ММ." });
            var now = state.Read().Snapshot?.SqlNow?.DateTime ?? DateTime.Today;
            var start = monthStart ?? new DateTime(now.Year, now.Month, 1);
            var end = monthEnd ?? start.AddMonths(1);
            if (string.IsNullOrWhiteSpace(key) || key.Length > 120)
                return Results.BadRequest(new { error = "Некорректный код сверки." });
            var cacheKey = $"monthly-missing:{key}:{start:yyyy-MM}";
            try
            {
                var result = await cache.GetOrCreateAsync(cacheKey, TimeSpan.FromMinutes(2),
                    () => telemetry.MeasureAsync("analytics/monthly-missing",
                        () => coverage.ReadMissingAsync(key, start, end, options.Value.QueryTimeoutSeconds, token)),
                    refresh == true, token);
                return result is null ? Results.NotFound(new { error = "Неизвестный маршрут сверки." }) : Results.Ok(result);
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Не удалось загрузить причины (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapGet("/api/coverage-settings", (SqlMonthlyCoverage coverage, AccessGuard access, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var settings = coverage.ReadSettings();
                return Results.Ok(new
                {
                    settings.Cards,
                    settings.Revision,
                    settings.AvailableSqlFiles,
                    editable = features.EditProfiles && access.ResolveRole(context) == AccessRole.Admin
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "Не удалось прочитать настройки полноты обмена." }, statusCode: 503);
            }
        });

        app.MapGet("/api/coverage-settings/discover", async (SqlMonthlyCoverage coverage, IOptions<MonitoringOptions> options,
            HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Автопоиск вьюх БД недоступен." }, statusCode: 503);
            try
            {
                var pairs = await coverage.DiscoverWebPairsAsync(options.Value.QueryTimeoutSeconds, token);
                return Results.Ok(new { pairs });
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Не удалось прочитать схему web (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapPut("/api/coverage-settings", (CoverageSettingsUpdate update, SqlMonthlyCoverage coverage,
            AccessGuard access, AnalyticsCache cache, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!access.CanEditProfiles(context))
                return Results.StatusCode(403);
            if (update.Cards is null || string.IsNullOrWhiteSpace(update.Revision))
                return Results.BadRequest(new { error = "Передайте список карточек и версию настроек (revision)." });
            try
            {
                if (!coverage.SaveSettings(update.Cards, update.Revision, out var newRevision))
                    return Results.Conflict(new { error = "Настройки полноты обмена изменились в другом окне. Обновите список и повторите сохранение." });
                return Results.Ok(new { revision = newRevision });
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (FileNotFoundException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "Не удалось сохранить файл monthly-coverage.json." }, statusCode: 503);
            }
        });

        app.MapPost("/api/coverage-settings/preview", async (CoveragePreviewRequest request, SqlMonthlyCoverage coverage,
            MonitorState state, AccessGuard access, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!access.CanEditProfiles(context))
                return Results.StatusCode(403);
            if (request.Card is null)
                return Results.BadRequest(new { error = "Укажите параметры карточки для проверки." });

            if (!coverage.TryValidateSpec(request.Card, out var clean, out var validationError))
                return Results.BadRequest(new { error = validationError });

            if (features.HistoryReadOnly)
                return Results.Ok(new { ok = true, sqlSkipped = true, message = "Параметры карточки корректны (SQL-опрос отключён)." });

            var now = state.Read().Snapshot?.SqlNow?.DateTime ?? DateTime.Today;
            var start = new DateTime(now.Year, now.Month, 1);
            var end = start.AddMonths(1);
            try
            {
                var card = await coverage.PreviewCardAsync(clean, start, end, options.Value.QueryTimeoutSeconds, token);
                return Results.Ok(new
                {
                    ok = card.Error is null,
                    sqlSkipped = false,
                    month = start.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                    card.Eligible,
                    card.Sent,
                    card.Missing,
                    card.Error
                });
            }
            catch (Exception error) when (error is InvalidDataException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Ошибка SQL при проверке карточки ({error.Number})." }, statusCode: 503);
            }
        });

        return app;
    }

    internal sealed record CoverageSettingsUpdate(MonthlyCoverageCardSpec[]? Cards, string? Revision);
    internal sealed record CoveragePreviewRequest(MonthlyCoverageCardSpec? Card);
}
