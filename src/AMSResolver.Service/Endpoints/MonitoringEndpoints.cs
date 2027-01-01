using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal static class MonitoringEndpoints
{
    public static WebApplication MapMonitoringEndpoints(this WebApplication app, ServiceFeatures features)
    {
        var monitorDirectory = Path.Combine(AppContext.BaseDirectory, "monitor");
        var monitorIndex = Path.Combine(monitorDirectory, "index.html");
        if (File.Exists(monitorIndex))
        {
            var monitorFiles = new PhysicalFileProvider(monitorDirectory);
            app.Lifetime.ApplicationStopped.Register(monitorFiles.Dispose);
            app.UseStaticFiles(new StaticFileOptions { FileProvider = monitorFiles, RequestPath = "/monitor" });
            app.MapGet("/monitor", () => Results.File(monitorIndex, "text/html; charset=utf-8"));
        }

        app.MapGet("/", () => Results.Redirect("/monitor/"));
        app.MapGet("/prototype.html", () => Results.Redirect("/monitor/"));

        app.MapGet("/api/status", async (MonitorState state, SqlHistoryStore history, DatagramServiceState datagram,
            AccessGuard access, IOptions<MonitoringOptions> options, AnalyticsCache cache, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = state.Read();
            var pollSeconds = options.Value.PollSeconds;
            var snapshotAgeSeconds = result.Snapshot is null
                ? (double?)null
                : Math.Max(0, (DateTimeOffset.UtcNow - result.Snapshot.CapturedAt).TotalSeconds);
            var isStale = result.Error is not null
                || (snapshotAgeSeconds.HasValue && snapshotAgeSeconds.Value > Math.Max(pollSeconds * 2.5, 60));

            int? openIncidentsCount = null;
            if (history.Configured)
            {
                try
                {
                    openIncidentsCount = await cache.GetOrCreateAsync(
                        "status:open-incidents",
                        TimeSpan.FromSeconds(20),
                        () => history.OpenIncidentCountAsync(token), token: token);
                }
                catch { /* non-blocking status count */ }
            }

            return Results.Ok(new
            {
                version = BuildInfo.Version,
                commit = BuildInfo.Commit,
                startedAtUtc = BuildInfo.StartedAtUtc,
                result.LastAttempt,
                lastSuccess = result.Snapshot?.CapturedAt,
                result.ConsecutiveFailures,
                result.Error,
                isStale,
                timeZone = options.Value.TimeZoneId,
                pollSeconds,
                openIncidentsCount,
                sourcePollingEnabled = !features.HistoryReadOnly,
                historyConfigured = history.Configured,
                historyWriteError = history.LastWriteError,
                datagram = datagram.Read(),
                access = access.DescribeAccess(context),
                customCatalog = options.Value.IsCustomCatalog,
                features = new
                {
                    instanceName = features.ProjectFeatures?.InstanceName,
                    enableCoverage = features.ProjectFeatures?.EnableCoverage ?? true,
                    enableWorkOrderTrace = features.ProjectFeatures?.EnableWorkOrderTrace ?? true
                }
            });
        });

        app.MapGet("/api/channels", (MonitorState state, DatagramServiceState datagram, ResolvedErrorsStore resolvedStore,
            IOptions<MonitoringOptions> options, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (resolvedStore.StorageError is { } storageError)
                return Results.Json(new { error = storageError }, statusCode: 503);
            if (features.HistoryReadOnly)
                return Results.Json(new { error = "SQL-опрос отключён. Доступен просмотр истории." }, statusCode: 503);
            var result = state.Read();
            var snapshot = result.Snapshot;
            if (snapshot is not null)
            {
                var manual = resolvedStore.ReadAll();
                if (manual.Count > 0)
                {
                    var adjusted = snapshot.Channels.Select(ch => Journal.Project(ch, manual)).ToArray();
                    snapshot = snapshot with { Channels = adjusted };
                }
            }
            return Results.Json(new
            {
                Snapshot = snapshot,
                result.LastAttempt,
                result.ConsecutiveFailures,
                result.Error,
                options.Value.PollSeconds,
                datagram = datagram.Read()
            }, statusCode: snapshot is null ? 503 : 200);
        });

        app.MapGet("/api/channel-catalog", (IOptions<MonitoringOptions> options, RouteProfiles profiles, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var routesByChannel = profiles.Read().Routes.Values
                .GroupBy(r => r.ChannelId.Replace('-', '_'), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var baseCatalog = options.Value.EffectiveCatalog();
            var entries = baseCatalog.Count > 0
                ? baseCatalog.Select(item =>
                {
                    var normalized = item.ChannelId.Replace('-', '_');
                    if (routesByChannel.TryGetValue(normalized, out var route) && string.IsNullOrWhiteSpace(item.Title))
                        return item with { Title = $"{route.Code} · {route.Name}" };
                    return item;
                }).ToArray()
                : routesByChannel.Values
                    .OrderBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
                    .Select(r => new ChannelCatalogEntry(r.ChannelId, $"{r.Code} · {r.Name}"))
                    .ToArray();

            return Results.Ok(entries);
        });

        app.MapGet("/api/history/polls", (int? limit, SqlHistoryStore history, CancellationToken token) =>
            EndpointHelpers.ReadHistoryAsync(history, () => history.PollsAsync(limit ?? 50, token)));

        app.MapGet("/api/incidents", (int? limit, bool? openOnly, long? id, SqlHistoryStore history, CancellationToken token) =>
            EndpointHelpers.ReadHistoryAsync(history, () => history.IncidentsAsync(limit ?? 50, token, openOnly == true, id)));

        app.MapGet("/api/incidents/notes", (IncidentNotesStore notes, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try { return Results.Ok(notes.ReadAll()); }
            catch (IOException)
            {
                return Results.Json(new { error = "Файл комментариев не читается. Требуется восстановление." }, statusCode: 503);
            }
        });

        app.MapGet("/api/incidents/{id:long}/activity", (long id, OperatorAudit audit) => Results.Ok(audit.Read(id)));

        app.MapPut("/api/incidents/{id:long}/note", (long id, IncidentNoteRequest request, IncidentNotesStore notes,
            OperatorAudit audit, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanAddNotes(context))
                return Results.StatusCode(403);
            try
            {
                var saved = audit.Record("incident", id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    request.Status?.Trim().ToLowerInvariant() ?? "", access.ResolveRole(context),
                    () => notes.Save(id, request.Status ?? "", request.Author ?? "", request.Comment ?? ""),
                    access.ResolveActor(context));
                return Results.Ok(saved);
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (IOException)
            {
                return Results.Json(new { error = "Не удалось сохранить комментарий к инциденту." }, statusCode: 503);
            }
        });

        app.MapGet("/api/notifications/status", (NotificationRegistry registry, AccessGuard access, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new
            {
                status = registry.ReadSnapshot(),
                editable = access.ResolveRole(context) == AccessRole.Admin
            });
        });

        app.MapPost("/api/maintenance-windows", (MaintenanceWindowRequest request, NotificationRegistry registry, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanManageMaintenance(context))
                return Results.StatusCode(403);
            if (request.StartUtc is null || request.EndUtc is null)
                return Results.BadRequest(new { error = "Укажите время начала и окончания окна обслуживания." });
            try
            {
                var created = registry.AddWindow(request.Name ?? "", request.StartUtc.Value, request.EndUtc.Value);
                return Results.Ok(created);
            }
            catch (InvalidDataException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
            catch (IOException)
            {
                return Results.Json(new { error = "Не удалось сохранить окно обслуживания." }, statusCode: 503);
            }
        });

        app.MapDelete("/api/maintenance-windows/{id}", (string id, NotificationRegistry registry, AccessGuard access, HttpContext context) =>
        {
            if (!access.CanManageMaintenance(context))
                return Results.StatusCode(403);
            return registry.RemoveWindow(id) ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }

    internal sealed record IncidentNoteRequest(string? Status, string? Author, string? Comment);
    internal sealed record MaintenanceWindowRequest(string? Name, DateTimeOffset? StartUtc, DateTimeOffset? EndUtc);
}
