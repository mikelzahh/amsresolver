using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal static class RouteEndpoints
{
    public static WebApplication MapRouteEndpoints(this WebApplication app, ServiceFeatures features)
    {
        app.MapGet("/api/pilot/{code}", async (string code, string? period, string? month, SqlPilotSource source, RouteProfiles profiles, SqlHistoryStore history,
            SqlTelemetry telemetry, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Доступен просмотр истории." }, statusCode: 503);
            period ??= "latest";
            if (period is not ("latest" or "current"))
                return Results.NotFound();
            if (!EndpointHelpers.TryParseMonth(month, out var monthStart, out var monthEnd))
                return Results.BadRequest(new { error = "Укажите месяц в формате ГГГГ-ММ." });
            var catalog = profiles.Read();
            if (!catalog.Routes.TryGetValue(code, out var profile) || !EndpointHelpers.IsSelected(options.Value, profile.ChannelId))
                return catalog.Error is not null && catalog.Routes.Count == 0
                    ? Results.Json(new { error = catalog.Error }, statusCode: 503)
                    : Results.NotFound();
            var operation = $"pilot/{profile.Code.ToUpperInvariant()}";
            try
            {
                var result = await telemetry.MeasureAsync(operation,
                    () => source.ReadAsync(profile, period, options.Value.QueryTimeoutSeconds, token, monthStart, monthEnd));
                await history.RecordAsync(new(operation, "M09", true), token);
                return Results.Ok(result);
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (Exception error) when (error is SqlException or InvalidCastException or IndexOutOfRangeException or InvalidOperationException)
            {
                var message = error is SqlException sqlError
                    ? $"Ошибка SQL-проверки ({sqlError.Number})."
                    : "Некорректная структура результата SQL-проверки.";
                await history.RecordAsync(new($"pilot/{profile.Code.ToUpperInvariant()}", "M09", false, message), token);
                return Results.Json(new { error = message }, statusCode: 503);
            }
        });

        app.MapGet("/api/routes", (RouteProfiles profiles, IOptions<MonitoringOptions> options, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var catalog = profiles.Read();
            return Results.Ok(new
            {
                routes = catalog.Routes.Values.Where(route => EndpointHelpers.IsSelected(options.Value, route.ChannelId)).Select(route =>
                    new
                    {
                        route.Code,
                        route.ChannelId,
                        route.Name,
                        route.Keys,
                        Rules = new[]
                        {
                            new { Code = "M04", Name = "Старт по расписанию", Enabled = route.ScheduleCheck is not null, ThresholdMinutes = route.ScheduleCheck?.ThresholdMinutes },
                            new { Code = "M05", Name = "Длительность запуска", Enabled = route.RunCheck is not null, ThresholdMinutes = route.RunCheck?.ThresholdMinutes },
                            new { Code = "M06", Name = "Окончательная ошибка", Enabled = route.FinalErrorSql is not null, ThresholdMinutes = (int?)null },
                            new { Code = "M07", Name = "Просрочка в очереди", Enabled = route.QueueCheck is not null, ThresholdMinutes = route.QueueCheck?.ThresholdMinutes },
                            new { Code = "M08", Name = "Сверка с очередью", Enabled = route.ReconciliationSql is not null, ThresholdMinutes = (int?)null }
                        }
                    }),
                catalog.Error
            });
        });

        app.MapGet("/api/route-settings", (RouteProfiles profiles, AccessGuard access, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var settings = profiles.ReadSettings();
                return Results.Ok(new
                {
                    settings.Profiles,
                    settings.Revision,
                    editable = features.EditProfiles && access.ResolveRole(context) == AccessRole.Admin
                });
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "Не удалось прочитать файл профилей." }, statusCode: 503);
            }
        });

        app.MapPut("/api/route-settings", (RouteSettingsUpdate update, RouteProfiles profiles, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanEditProfiles(context))
                return Results.StatusCode(403);
            if (update.Profile is null || string.IsNullOrEmpty(update.Revision))
                return Results.BadRequest(new { error = "Укажите профиль и версию настроек." });
            try
            {
                var author = context.Request.Headers["X-AMSResolver-Author"].FirstOrDefault();
                return profiles.Save(update.Profile, update.Create, update.Revision, string.IsNullOrWhiteSpace(author) ? null : author.Trim())
                    ? Results.NoContent()
                    : Results.Conflict(new { error = "Профили изменились или код уже занят. Обновите список и повторите правку." });
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (FileNotFoundException)
            {
                return Results.BadRequest(new { error = "Файл профилей или указанный SQL-шаблон отсутствует." });
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "Не удалось сохранить файл профилей." }, statusCode: 503);
            }
        });

        app.MapPost("/api/route-settings/preview", async (RoutePreviewRequest request, RouteProfiles profiles,
            SqlPilotSource pilotSource, AccessGuard access, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!access.CanEditProfiles(context))
                return Results.StatusCode(403);
            if (request.Profile is null)
                return Results.BadRequest(new { error = "Укажите профиль для проверки." });

            RouteProfile compiled;
            try
            {
                compiled = profiles.BuildPreviewProfile(request.Profile);
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (FileNotFoundException)
            {
                return Results.BadRequest(new { error = "Указанный SQL-шаблон не найден в каталоге Routes." });
            }

            if (features.HistoryReadOnly)
                return Results.Ok(new { ok = true, sqlSkipped = true, message = "Структура и SQL-шаблоны валидны (опрос SQL отключён)." });

            try
            {
                var result = await pilotSource.ReadAsync(compiled, "latest", options.Value.QueryTimeoutSeconds, token);
                return Results.Ok(new
                {
                    ok = true,
                    sqlSkipped = false,
                    from = result.From,
                    to = result.To,
                    packages = result.Totals.Packages,
                    completed = result.Totals.Completed,
                    channelRows = result.Totals.ChannelRows,
                    queueCount = result.Queue?.Count,
                    reconciliationExpected = result.Reconciliation?.Expected,
                    reconciliationMissing = result.Reconciliation?.Missing
                });
            }
            catch (SourceConnectionException error)
            {
                return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503);
            }
            catch (Exception error) when (error is SqlException or InvalidCastException or IndexOutOfRangeException or InvalidOperationException)
            {
                var message = error is SqlException sqlError
                    ? $"SQL-запрос вернул ошибку (SQL {sqlError.Number}): {sqlError.Message}"
                    : "Структура столбцов SQL-запроса не соответствует профилю.";
                return Results.BadRequest(new { error = message });
            }
        });

        app.MapGet("/api/route-settings/history", (RouteProfiles profiles, AccessGuard access, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new
            {
                items = profiles.ReadHistory(),
                editable = features.EditProfiles && access.ResolveRole(context) == AccessRole.Admin
            });
        });

        app.MapPost("/api/route-settings/rollback", (RouteRollbackRequest request, RouteProfiles profiles, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanEditProfiles(context))
                return Results.StatusCode(403);
            if (string.IsNullOrWhiteSpace(request.VersionId))
                return Results.BadRequest(new { error = "Укажите версию для отката." });
            try
            {
                var author = string.IsNullOrWhiteSpace(request.Author) ? "Локальный администратор" : request.Author.Trim();
                return profiles.Rollback(request.VersionId, author)
                    ? Results.NoContent()
                    : Results.NotFound(new { error = "Снимок указанной версии не найден." });
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                return Results.Json(new { error = "Не удалось выполнить откат профилей." }, statusCode: 503);
            }
        });

        return app;
    }

    internal sealed record RoutePreviewRequest(RouteProfiles.RouteEntry? Profile);
    internal sealed record RouteRollbackRequest(string? VersionId, string? Author);
}
