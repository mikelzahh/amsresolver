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
builder.Services.AddSingleton<MonitorState>();
builder.Services.AddHostedService<MonitorWorker>();

var app = builder.Build();
var frontend = Path.Combine(AppContext.BaseDirectory, "prototype.html");
app.MapGet("/", () => Results.File(frontend, "text/html; charset=utf-8"));
app.MapGet("/prototype.html", () => Results.File(frontend, "text/html; charset=utf-8"));
app.MapGet("/AMSResolver_snapshot.local.js", () => Results.NoContent());
app.MapGet("/api/status", (MonitorState state, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var result = state.Read();
    return Results.Ok(new { result.LastAttempt, lastSuccess = result.Snapshot?.CapturedAt,
        result.ConsecutiveFailures, result.Error, isStale = result.Error is not null });
});
app.MapGet("/api/channels", (MonitorState state, IOptions<MonitoringOptions> options, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var result = state.Read();
    return Results.Json(new { result.Snapshot, result.LastAttempt, result.ConsecutiveFailures, result.Error, options.Value.PollSeconds }, statusCode: result.Snapshot is null ? 503 : 200);
});
app.MapGet("/api/pilot/{code}", async (string code, string? period, SqlPilotSource source, RouteProfiles profiles,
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
        return Results.Ok(await source.ReadAsync(profile, period, options.Value.QueryTimeoutSeconds, token));
    }
    catch (SqlException error)
    {
        return Results.Json(new { error = $"Ошибка SQL Server ({error.Number})." }, statusCode: 503);
    }
});
app.MapGet("/api/routes", (RouteProfiles profiles, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var catalog = profiles.Read();
    return Results.Ok(new { routes = catalog.Routes.Values.Select(route =>
        new { route.Code, route.ChannelId, route.Name, route.Keys }), catalog.Error });
});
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
