using AMSResolver.Service;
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
app.MapGet("/api/pilot/{code}", async (string code, string? period, SqlPilotSource source,
    IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    period ??= "latest";
    if (!SqlPilotSource.Supports(code) || period is not ("latest" or "current"))
        return Results.NotFound();
    try
    {
        return Results.Ok(await source.ReadAsync(code, period, options.Value.QueryTimeoutSeconds, token));
    }
    catch (SqlException error)
    {
        return Results.Json(new { error = $"Ошибка SQL Server ({error.Number})." }, statusCode: 503);
    }
});
app.Run();
