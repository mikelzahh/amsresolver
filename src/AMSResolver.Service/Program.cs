using AMSResolver.Service;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options => options.ServiceName = "AMSResolver");
builder.Services.AddOptions<MonitoringOptions>()
    .BindConfiguration("Monitoring")
    .Validate(o => o.PollSeconds >= 10 && o.QueryTimeoutSeconds is >= 1 and <= 120,
              "Invalid SQL polling interval or timeout.")
    .ValidateOnStart();

var connectionString = builder.Configuration.GetConnectionString("Amos");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Set ConnectionStrings__Amos before launching AMSResolver.");

var sql = new SqlConnectionStringBuilder(connectionString)
{
    ApplicationName = "AMSResolver Service",
    PersistSecurityInfo = false
};
builder.Services.AddSingleton(new SqlMonitorSource(sql.ConnectionString));
builder.Services.AddSingleton(new SqlPilotSource(sql.ConnectionString));
builder.Services.AddSingleton(new SqlGenerationSource(sql.ConnectionString));
var profileDirectory = builder.Configuration["RouteProfiles:Directory"];
builder.Services.AddSingleton(new RouteProfiles(
    Path.GetFullPath(profileDirectory ?? "Routes", AppContext.BaseDirectory)));
var historySetting = builder.Configuration.GetConnectionString("History");
string? historyConnection = null;
if (!string.IsNullOrWhiteSpace(historySetting))
{
    var historySql = new SqlConnectionStringBuilder(historySetting)
    {
        ApplicationName = "AMSResolver History",
        PersistSecurityInfo = false,
        ConnectTimeout = 5
    };
    if (string.IsNullOrWhiteSpace(historySql.InitialCatalog) ||
        new[] { sql.InitialCatalog, "amos", "amos_ii", "master", "model", "msdb", "tempdb" }
            .Contains(historySql.InitialCatalog, StringComparer.OrdinalIgnoreCase))
        throw new InvalidOperationException("Configure a separate SQL database for history.");
    historyConnection = historySql.ConnectionString;
}
builder.Services.AddSingleton(services =>
    new SqlHistoryStore(historyConnection, services.GetRequiredService<ILogger<SqlHistoryStore>>()));
builder.Services.AddSingleton<MonitorState>();
builder.Services.AddHostedService<MonitorWorker>();

var app = builder.Build();
var frontend = Path.Combine(AppContext.BaseDirectory, "prototype.html");
app.MapGet("/", () => Results.File(frontend, "text/html; charset=utf-8"));
app.MapGet("/prototype.html", () => Results.File(frontend, "text/html; charset=utf-8"));
app.MapGet("/AMSResolver_snapshot.local.js", () => Results.NoContent());
app.MapGet("/api/status", (MonitorState state, SqlHistoryStore history, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var result = state.Read();
    return Results.Ok(new { result.LastAttempt, lastSuccess = result.Snapshot?.CapturedAt,
        result.ConsecutiveFailures, result.Error, isStale = result.Error is not null,
        historyConfigured = history.Configured, historyWriteError = history.LastWriteError });
});
app.MapGet("/api/channels", (MonitorState state, IOptions<MonitoringOptions> options, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var result = state.Read();
    return Results.Json(new { result.Snapshot, result.LastAttempt, result.ConsecutiveFailures, result.Error, options.Value.PollSeconds }, statusCode: result.Snapshot is null ? 503 : 200);
});
app.MapGet("/api/pilot/{code}", async (string code, string? period, SqlPilotSource source, RouteProfiles profiles, SqlHistoryStore history,
    IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    period ??= "latest";
    if (period is not ("latest" or "current"))
        return Results.NotFound();
    var catalog = profiles.Read();
    if (!catalog.Routes.TryGetValue(code, out var profile))
        return catalog.Error is not null && catalog.Routes.Count == 0
            ? Results.Json(new { error = catalog.Error }, statusCode: 503)
            : Results.NotFound();
    try
    {
        var result = await source.ReadAsync(profile, period, options.Value.QueryTimeoutSeconds, token);
        await history.RecordAsync(new($"pilot/{profile.Code.ToUpperInvariant()}", "M09", true), token);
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
app.MapGet("/api/routes", (RouteProfiles profiles, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var catalog = profiles.Read();
    return Results.Ok(new { routes = catalog.Routes.Values.Select(route =>
        new { route.Code, route.ChannelId, route.Name, route.Keys }), catalog.Error });
});
app.MapGet("/api/history/polls", (int? limit, SqlHistoryStore history, CancellationToken token) =>
    ReadHistoryAsync(history, () => history.PollsAsync(limit ?? 50, token)));
app.MapGet("/api/incidents", (int? limit, SqlHistoryStore history, CancellationToken token) =>
    ReadHistoryAsync(history, () => history.IncidentsAsync(limit ?? 50, token)));

app.MapGet("/api/generation/{channel}", async (string channel, MonitorState state, SqlGenerationSource source,
    IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (!IsOutgoing(state, channel)) return Results.NotFound();
    try { return Results.Ok(await source.CaptureAsync(channel, options.Value.QueryTimeoutSeconds, token)); }
    catch (SqlException error) { return GenerationUnavailable(error.Number); }
    catch (ArgumentException) { return Results.BadRequest(new { error = "Код канала не поддерживается." }); }
});
app.MapGet("/api/generation/{channel}/deliveries", async (string channel, string? afterId, string capturedAt,
    string launchAt, MonitorState state, SqlGenerationSource source, IOptions<MonitoringOptions> options,
    HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (!IsOutgoing(state, channel)) return Results.NotFound();
    decimal? baseline = null;
    if (afterId is not null)
    {
        if (!decimal.TryParse(afterId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            return Results.BadRequest(new { error = "Некорректный DeliveryID исходного снимка." });
        baseline = parsed;
    }
    if (!TrySqlTime(capturedAt, out var captured) || !TrySqlTime(launchAt, out var launch) || launch < captured)
        return Results.BadRequest(new { error = "Укажите время фактического запуска в часовом поясе SQL Server после исходного снимка." });
    try { return Results.Ok(await source.ObserveAsync(channel, baseline, captured, launch,
        options.Value.QueryTimeoutSeconds, token)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (SqlException error) { return GenerationUnavailable(error.Number); }
});

app.Run();

static bool IsOutgoing(MonitorState state, string channel) => state.Read().Snapshot?.Channels.Any(item =>
    item.Direction == "outgoing" && string.Equals(item.ChannelId, channel, StringComparison.Ordinal)) == true;

static bool TrySqlTime(string value, out DateTime result) =>
    DateTime.TryParseExact(value,
        ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"],
        CultureInfo.InvariantCulture, DateTimeStyles.None, out result);

static IResult GenerationUnavailable(int code) =>
    Results.Json(new { error = $"Проверка генерации недоступна. Ошибка SQL Server ({code})." }, statusCode: 503);

static async Task<IResult> ReadHistoryAsync<T>(SqlHistoryStore history, Func<Task<IReadOnlyList<T>>> read)
{
    if (!history.Configured)
        return Results.Json(new { error = "Хранилище истории не настроено." }, statusCode: 503);
    try { return Results.Ok(await read()); }
    catch (SqlException error)
    {
        return Results.Json(new { error = $"Хранилище истории SQL Server недоступно ({error.Number})." },
            statusCode: 503);
    }
}
