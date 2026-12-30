using System.Text.Json;
using AMSResolver.Service;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(options => options.ServiceName = "AMSResolver");
builder.Services.AddOptions<MonitoringOptions>()
    .BindConfiguration("Monitoring")
    .Validate(o => o.PollSeconds >= 10 && o.QueryTimeoutSeconds is >= 1 and <= 120,
              "Invalid SQL polling interval or timeout.")
    .ValidateOnStart();

var historyReadOnly = builder.Configuration.GetValue<bool>("History:ReadOnly");
var connectionString = historyReadOnly ? "" : builder.Configuration.GetConnectionString("Amos");
if (!historyReadOnly && string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Set ConnectionStrings__Amos before launching AMSResolver.");

var sql = new SqlConnectionStringBuilder(connectionString)
{
    ApplicationName = "AMSResolver Service",
    PersistSecurityInfo = false
};
builder.Services.AddSingleton(new SqlMonitorSource(sql.ConnectionString));
builder.Services.AddSingleton(new SqlPilotSource(sql.ConnectionString));
builder.Services.AddSingleton(new SqlPackageSource(sql.ConnectionString));
builder.Services.AddSingleton(new SqlGenerationSource(sql.ConnectionString,
    builder.Configuration.GetValue<bool>("Generation:BlocksOnUnresolvedPackages")));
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
builder.Services.AddSingleton<DatagramServiceState>();
var datagramServiceName = builder.Configuration["Datagram:WindowsServiceName"]?.Trim();
var datagramPollSeconds = builder.Configuration.GetValue("Datagram:PollSeconds", 30);
var activityTimeoutSeconds = builder.Configuration.GetValue("Datagram:ActivityTimeoutSeconds", 0);
if (datagramServiceName?.Length > 80 || datagramPollSeconds is < 5 or > 3600)
    throw new InvalidOperationException("Invalid Datagram service name or poll interval.");
if (activityTimeoutSeconds != 0 && (string.IsNullOrEmpty(datagramServiceName) ||
    activityTimeoutSeconds <= datagramPollSeconds || activityTimeoutSeconds > 86400))
    throw new InvalidOperationException("M03 requires a Windows service name and a timeout longer than the poll interval, up to 86400 seconds.");
if (!historyReadOnly)
{
    builder.Services.AddHostedService<MonitorWorker>();
    builder.Services.AddHostedService<RouteMonitorWorker>();
    if (!string.IsNullOrEmpty(datagramServiceName))
        builder.Services.AddHostedService(services => new DatagramServiceWorker(datagramServiceName,
            datagramPollSeconds, services.GetRequiredService<DatagramServiceState>(),
            services.GetRequiredService<SqlHistoryStore>(), services.GetRequiredService<ILogger<DatagramServiceWorker>>(),
            activityTimeoutSeconds));
}

var testNotifications = builder.Configuration.GetSection("TestNotifications");
var testDestinations = testNotifications.GetSection("Destinations").GetChildren().ToList();
if (!string.IsNullOrWhiteSpace(testNotifications["Webhook"]))
    testDestinations.Add(testNotifications);
var queueDirectories = new HashSet<string>(OperatingSystem.IsWindows()
    ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
foreach (var destination in testDestinations)
{
    var checkKey = destination["CheckKey"];
    var queueDirectory = destination["QueueDirectory"];
    if (!Uri.TryCreate(destination["Webhook"], UriKind.Absolute, out var webhook) ||
        webhook.Scheme != Uri.UriSchemeHttp || !webhook.IsLoopback ||
        string.IsNullOrWhiteSpace(checkKey) || checkKey.Length > 160 ||
        string.IsNullOrWhiteSpace(queueDirectory) || !Path.IsPathFullyQualified(queueDirectory) ||
        historyConnection is null ||
        !string.Equals(new SqlConnectionStringBuilder(historyConnection).InitialCatalog,
            "amos_test1", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("TestNotifications requires a loopback HTTP webhook, a check key, an absolute queue directory and amos_test1 history.");
    queueDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(queueDirectory));
    if (!queueDirectories.Add(queueDirectory))
        throw new InvalidOperationException("Each test notification destination requires its own queue directory.");
    builder.Services.AddSingleton<IHostedService>(services => new TestNotificationWorker(
        services.GetRequiredService<SqlHistoryStore>(), webhook, checkKey, queueDirectory,
        services.GetRequiredService<ILogger<TestNotificationWorker>>()));
}

var app = builder.Build();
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
app.MapGet("/api/status", (MonitorState state, SqlHistoryStore history, DatagramServiceState datagram, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var result = state.Read();
    return Results.Ok(new { result.LastAttempt, lastSuccess = result.Snapshot?.CapturedAt,
        result.ConsecutiveFailures, result.Error, isStale = result.Error is not null, sourcePollingEnabled = !historyReadOnly,
        historyConfigured = history.Configured, historyWriteError = history.LastWriteError, datagram = datagram.Read() });
});
app.MapGet("/api/channels", (MonitorState state, DatagramServiceState datagram, IOptions<MonitoringOptions> options, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (historyReadOnly)
        return Results.Json(new { error = "SQL-опрос отключён. Доступен просмотр истории." }, statusCode: 503);
    var result = state.Read();
    return Results.Json(new { result.Snapshot, result.LastAttempt, result.ConsecutiveFailures, result.Error, options.Value.PollSeconds, datagram = datagram.Read() }, statusCode: result.Snapshot is null ? 503 : 200);
});
app.MapGet("/api/pilot/{code}", async (string code, string? period, SqlPilotSource source, RouteProfiles profiles, SqlHistoryStore history,
    IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (historyReadOnly)
        return Results.Json(new { error = "SQL-опрос отключён. Доступен просмотр истории." }, statusCode: 503);
    period ??= "latest";
    if (period is not ("latest" or "current"))
        return Results.NotFound();
    var catalog = profiles.Read();
    if (!catalog.Routes.TryGetValue(code, out var profile) || !IsSelected(options.Value, profile.ChannelId))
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
app.MapGet("/api/routes", (RouteProfiles profiles, IOptions<MonitoringOptions> options, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var catalog = profiles.Read();
    return Results.Ok(new { routes = catalog.Routes.Values.Where(route => IsSelected(options.Value, route.ChannelId)).Select(route =>
        new
        {
            route.Code, route.ChannelId, route.Name, route.Keys,
            Rules = new[]
            {
                new { Code = "M04", Name = "Старт по расписанию", Enabled = route.ScheduleCheck is not null, ThresholdMinutes = route.ScheduleCheck?.ThresholdMinutes },
                new { Code = "M05", Name = "Длительность запуска", Enabled = route.RunCheck is not null, ThresholdMinutes = route.RunCheck?.ThresholdMinutes },
                new { Code = "M06", Name = "Окончательная ошибка", Enabled = route.FinalErrorSql is not null, ThresholdMinutes = (int?)null },
                new { Code = "M07", Name = "Просрочка в очереди", Enabled = route.QueueCheck is not null, ThresholdMinutes = route.QueueCheck?.ThresholdMinutes },
                new { Code = "M08", Name = "Сверка с очередью", Enabled = route.ReconciliationSql is not null, ThresholdMinutes = (int?)null }
            }
        }), catalog.Error });
});
var editProfiles = builder.Configuration.GetValue<bool>("RouteProfiles:EnableEditing");
app.MapGet("/api/route-settings", (RouteProfiles profiles, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    try
    {
        var settings = profiles.ReadSettings();
        return Results.Ok(new { settings.Profiles, settings.Revision, editable = editProfiles && IsLocalProfileRequest(context) });
    }
    catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
    {
        return Results.Json(new { error = "Не удалось прочитать файл профилей." }, statusCode: 503);
    }
});
app.MapPut("/api/route-settings", (RouteSettingsUpdate update, RouteProfiles profiles, HttpContext context) =>
{
    if (!editProfiles || !IsLocalProfileRequest(context) || context.Request.Headers["X-AMSResolver-Edit"] != "1")
        return Results.StatusCode(403);
    if (update.Profile is null || string.IsNullOrEmpty(update.Revision))
        return Results.BadRequest(new { error = "Укажите профиль и версию настроек." });
    try
    {
        return profiles.Save(update.Profile, update.Create, update.Revision)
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

app.MapGet("/api/history/polls", (int? limit, SqlHistoryStore history, CancellationToken token) =>
    ReadHistoryAsync(history, () => history.PollsAsync(limit ?? 50, token)));
app.MapGet("/api/incidents", (int? limit, SqlHistoryStore history, CancellationToken token) =>
    ReadHistoryAsync(history, () => history.IncidentsAsync(limit ?? 50, token)));

var packageBodyEnabled = builder.Configuration.GetValue<bool>("PackageBody:Enabled");
app.MapGet("/api/packages/body", async (string channel, string deliveryId, MonitorState state,
    SqlPackageSource source, IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    if (!packageBodyEnabled || !IsLocalProfileRequest(context))
        return Results.Json(new { error = "Просмотр содержимого пакетов отключён или доступен только на сервере." }, statusCode: 403);
    if (historyReadOnly)
        return Results.Json(new { error = "Чтение источника отключено." }, statusCode: 503);
    if (!SqlPackageSource.TryParseId(deliveryId, out var id))
        return Results.BadRequest(new { error = "Некорректный номер пакета." });
    if (state.Read().Snapshot?.Channels.Any(item => item.ChannelId == channel) != true)
        return Results.NotFound(new { error = "Канал отсутствует в каталоге проекта." });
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
    if (historyReadOnly) return Results.Json(new { error = "SQL-опрос отключён. Доступен просмотр истории." }, statusCode: 503);
    if (state.Read().Snapshot?.Channels.Any(item => item.ChannelId == channel) != true)
        return Results.NotFound(new { error = "Канал отсутствует в каталоге проекта." });

    decimal? id = null;
    if (deliveryId is not null)
    {
        if (!SqlPackageSource.TryParseId(deliveryId, out var parsed))
            return Results.BadRequest(new { error = "Укажите числовой DeliveryID." });
        id = parsed;
    }
    try
    {
        var routes = profiles.Read().Routes.Values.Where(route => SameChannel(route.ChannelId, channel)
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
var orderTraceMappings = new Dictionary<string, string>(
    builder.Configuration.GetSection("WorkOrderTrace:ChannelMappings").Get<Dictionary<string, string>>() ?? new(),
    StringComparer.OrdinalIgnoreCase);
var orderTraceTables = new Dictionary<string, string>(
    builder.Configuration.GetSection("WorkOrderTrace:JournalTables").Get<Dictionary<string, string>>() ?? new(),
    StringComparer.OrdinalIgnoreCase);
var orderTraceIncoming = new HashSet<string>(
    builder.Configuration.GetSection("WorkOrderTrace:IncomingChannels").Get<string[]>() ?? [],
    StringComparer.OrdinalIgnoreCase);
app.MapGet("/api/work-orders/trace", async (string wono, MonitorState state, SqlGenerationSource source,
    IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
{
    context.Response.Headers.CacheControl = "no-store";
    wono = wono.Trim();
    if (wono.Length is 0 or > 100)
        return Results.BadRequest(new { error = "Введите номер наряда длиной до 100 символов." });
    var snapshot = state.Read().Snapshot;
    if (snapshot is null)
        return Results.Json(new { error = "Каталог каналов пока недоступен." }, statusCode: 503);
    var channels = snapshot.Channels.Where(channel => channel.Direction == "outgoing" ||
        (channel.Direction == "incoming" && orderTraceIncoming.Any(configured => SameChannel(configured, channel.ChannelId))))
        .Select(channel => (channel.ChannelId, Incoming: channel.Direction == "incoming")).ToArray();
    try { return Results.Ok(await source.TraceOrderAsync(wono, channels, orderTraceMappings, orderTraceTables, options.Value.QueryTimeoutSeconds, token)); }
    catch (SqlException error)
    {
        return Results.Json(new { error = $"Не удалось прочитать наряд. Ошибка SQL Server ({error.Number})." }, statusCode: 503);
    }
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

static bool IsSelected(MonitoringOptions options, string channel) => options.IncludesChannel(channel);

static bool SameChannel(string left, string right) => MonitoringOptions.SameChannel(left, right);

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

static bool IsLocalProfileRequest(HttpContext context) =>
    context.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address) &&
    (context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1");

sealed record RouteSettingsUpdate(RouteProfiles.RouteEntry? Profile, string Revision, bool Create);