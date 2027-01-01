using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal static class PackageEndpoints
{
    public static WebApplication MapPackageEndpoints(this WebApplication app, ServiceFeatures features)
    {
        app.MapGet("/api/delivery-errors", async (string? channel, string? before, string? month, int? days, string? from, string? to, bool? openOnly, SqlPackageSource source,
            MonitorState state, ResolvedErrorsStore resolvedStore, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "Чтение источника отключено." }, statusCode: 503);
            if (channel?.Length > 100)
                return Results.BadRequest(new { error = "Некорректный идентификатор канала." });
            if (!JournalPeriod.TryCreate(month,days,from,to,out var period))
                return Results.BadRequest(new { error = "Укажите месяц, число дней или корректные границы периода." });
            decimal? cursor = null;
            if (before is not null)
            {
                if (!SqlPackageSource.TryParseId(before, out var id))
                    return Results.BadRequest(new { error = "Некорректный номер страницы журнала." });
                cursor = id;
            }
            try
            {
                if (resolvedStore.StorageError is { } storageError)
                    return Results.Json(new { error = storageError }, statusCode: 503);
                var manual = resolvedStore.ReadAll();
                var poll = state.Read();
                var snapshot = poll.Snapshot;
                if (openOnly == true && snapshot?.SqlNow == null)
                    return Results.Json(new { error = "Первый срез ещё не получен." }, statusCode: 503);
                var selection = openOnly == true
                    ? Journal.Select(snapshot!.Channels.Select(c => Journal.Project(c, manual)), false, channel,
                        period.StartAt(snapshot.SqlNow!.Value.DateTime), period.EndAt(snapshot.SqlNow.Value.DateTime), cursor)
                    : null;
                var page = selection?.Total == 0 || selection?.Ids.Length == 0 ? new DeliveryErrorsPage([], [], null, null) :
                    await source.ReadErrorsAsync(channel, cursor, options.Value.QueryTimeoutSeconds, token,
                        period.Start, period.End, period.Days, openOnly == true, selection?.Ids,
                        options.Value.MovementEvidenceChannels);
                var enriched = page.Packages.Select(pkg =>
                    manual.ContainsKey(ResolvedErrorsStore.MakeKey("package", pkg.DeliveryId))
                        ? pkg with { ManuallyResolved = true }
                        : pkg).ToArray();
                return Results.Ok(page with
                {
                    Packages = enriched, NextBefore = selection?.NextBefore ?? page.NextBefore,
                    Total = selection?.Total, CapturedAt = selection == null ? DateTimeOffset.UtcNow : snapshot?.CapturedAt,
                    Stale = selection != null && (poll.Error != null || DateTimeOffset.UtcNow - snapshot!.CapturedAt >
                        TimeSpan.FromSeconds(Math.Max(60, options.Value.PollSeconds * 2.5))),
                    Changed = selection != null && (selection.Ids.Length != enriched.Length ||
                        enriched.Any(e => e.Resolved || e.SupersededByDeliveryId != null))
                });
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Журнал ошибок недоступен (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapGet("/api/delivery-errors/wearego", async (string? channel, string? before, string? month, int? days, string? from, string? to, bool? openOnly, SqlPackageSource source,
            MonitorState state, ResolvedErrorsStore resolvedStore, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "Чтение источника отключено." }, statusCode: 503);
            if (channel?.Length > 100)
                return Results.BadRequest(new { error = "Некорректный идентификатор канала." });
            if (!JournalPeriod.TryCreate(month,days,from,to,out var period))
                return Results.BadRequest(new { error = "Укажите месяц, число дней или корректные границы периода." });
            decimal? cursor = null;
            if (before is not null)
            {
                if (!SqlPackageSource.TryParseId(before, out var id))
                    return Results.BadRequest(new { error = "Некорректный номер страницы журнала." });
                cursor = id;
            }
            try
            {
                if (resolvedStore.StorageError is { } storageError)
                    return Results.Json(new { error = storageError }, statusCode: 503);
                var manual = resolvedStore.ReadAll();
                var poll = state.Read();
                var snapshot = poll.Snapshot;
                if (openOnly == true && snapshot?.SqlNow == null)
                    return Results.Json(new { error = "Первый срез ещё не получен." }, statusCode: 503);
                var selection = openOnly == true
                    ? Journal.Select(snapshot!.Channels.Select(c => Journal.Project(c, manual)), true, channel,
                        period.StartAt(snapshot.SqlNow!.Value.DateTime), period.EndAt(snapshot.SqlNow.Value.DateTime), cursor)
                    : null;
                var page = selection?.Total == 0 || selection?.Ids.Length == 0 ? new WeAreGoErrorsPage([], null) :
                    await source.ReadWeAreGoErrorsAsync(channel, cursor, options.Value.QueryTimeoutSeconds, token,
                        period.Start, period.End, period.Days, selection?.Ids);
                var enriched = page.Items.Select(item =>
                    manual.ContainsKey(ResolvedErrorsStore.MakeKey("wearego", item.Id))
                        ? item with { ManuallyResolved = true }
                        : item).ToArray();
                return Results.Ok(page with
                {
                    Items = enriched, NextBefore = selection?.NextBefore ?? page.NextBefore,
                    Total = selection?.Total, CapturedAt = selection == null ? DateTimeOffset.UtcNow : snapshot?.CapturedAt,
                    Stale = selection != null && (poll.Error != null || DateTimeOffset.UtcNow - snapshot!.CapturedAt >
                        TimeSpan.FromSeconds(Math.Max(60, options.Value.PollSeconds * 2.5))),
                    Changed = selection != null && selection.Ids.Length != enriched.Length
                });
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return Results.Json(new { error = $"Журнал DeliveryWeAreGo недоступен (SQL {error.Number})." }, statusCode: 503);
            }
        });

        app.MapPost("/api/delivery-errors/resolve", (ResolveErrorRequest request, ResolvedErrorsStore resolvedStore,
            OperatorAudit audit, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanAddNotes(context))
                return Results.StatusCode(403);
            try
            {
                var saved = audit.Record(request.Kind?.Trim().ToLowerInvariant() ?? "", request.Id?.Trim() ?? "",
                    "close", access.ResolveRole(context),
                    () => resolvedStore.Resolve(request.Kind ?? "", request.Id ?? "", request.ChannelId, request.Comment),
                    access.ResolveActor(context));
                return Results.Ok(saved);
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (IOException)
            {
                return Results.Json(new { error = "Не удалось сохранить отметку о решении ошибки." }, statusCode: 503);
            }
        });

        app.MapDelete("/api/delivery-errors/resolve/{kind}/{id}", (string kind, string id, ResolvedErrorsStore resolvedStore,
            OperatorAudit audit, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanAddNotes(context))
                return Results.StatusCode(403);
            try
            {
                return audit.Record(kind.ToLowerInvariant(), id, "reopen", access.ResolveRole(context),
                    () => resolvedStore.Reopen(kind, id), access.ResolveActor(context)) ? Results.NoContent() : Results.NotFound();
            }
            catch (InvalidDataException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (IOException)
            {
                return Results.Json(new { error = "Не удалось снять отметку о решении ошибки." }, statusCode: 503);
            }
        });

        app.MapGet("/api/packages/body", async (string channel, string deliveryId, MonitorState state,
            SqlPackageSource source, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!features.PackageBodyEnabled || !EndpointHelpers.IsLocalProfileRequest(context))
                return Results.Json(new { error = "Просмотр содержимого пакетов отключён или доступен только на сервере." }, statusCode: 403);
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "Чтение источника отключено." }, statusCode: 503);
            if (!SqlPackageSource.TryParseId(deliveryId, out var id))
                return Results.BadRequest(new { error = "Некорректный номер пакета." });
            if (EndpointHelpers.ValidateChannelInCatalog(state, channel) is { } channelError)
                return channelError;
            try
            {
                var result = await source.ReadBodyAsync(channel, id, options.Value.QueryTimeoutSeconds, token);
                if (result is null)
                    return Results.NotFound(new { error = "Пакет не найден в выбранном канале." });
                if (result.TooLarge)
                    return Results.Json(new { error = "Содержимое превышает лимит просмотра 2 МиБ." }, statusCode: 413);
                return Results.Ok(new { result.Body });
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                return error.Number is 229 or 230
                    ? Results.Json(new { error = "У службы нет доступа к содержимому пакета." }, statusCode: 403)
                    : Results.Json(new { error = "Не удалось прочитать содержимое пакета." }, statusCode: 503);
            }
        });

        app.MapGet("/api/packages", async (string channel, string? deliveryId, string? profileCode,
            MonitorState state, RouteProfiles profiles, SqlPackageSource source, IOptions<MonitoringOptions> options,
            HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Доступен просмотр истории." }, statusCode: 503);
            if (EndpointHelpers.ValidateChannelInCatalog(state, channel) is { } channelError)
                return channelError;

            decimal? id = null;
            if (deliveryId is not null)
            {
                if (!SqlPackageSource.TryParseId(deliveryId, out var parsed))
                    return Results.BadRequest(new { error = "Укажите числовой DeliveryID." });
                id = parsed;
            }
            try
            {
                var routes = profiles.Read().Routes.Values.Where(route => EndpointHelpers.SameChannel(route.ChannelId, channel)
                    && route.RowsTable is not null && route.Keys.Package is not null).ToArray();
                var profile = routes.FirstOrDefault(route => string.Equals(route.Code, profileCode, StringComparison.OrdinalIgnoreCase));
                if (profile is null && routes.Length == 1) profile = routes[0];
                var timeout = options.Value.QueryTimeoutSeconds;
                var packages = await source.ReadAsync(channel, id, timeout, token);
                var lines = id is null || packages.Count == 0 ? null
                    : profile is not null ? await source.ReadRowsAsync(profile, channel, id.Value, timeout, token)
                    : new PackageLines(routes.Length == 0 ? "Для этого канала не настроен профиль строк."
                        : "Выберите профиль строк для этого канала.", [], false);
                return Results.Ok(new { packages, lines, profiles = routes.Select(route => new { route.Code, route.Name }) });
            }
            catch (SqlException error) { return Results.Json(new { error = $"Ошибка SQL Server ({error.Number})." }, statusCode: 503); }
            catch (SourceConnectionException error) { return Results.Json(new { error = $"Ошибка подключения к SQL Server ({error.SqlNumber})." }, statusCode: 503); }
        });

        return app;
    }

    internal sealed record ResolveErrorRequest(string? Kind, string? Id, string? ChannelId, string? Comment);
}
