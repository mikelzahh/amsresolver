using System.Globalization;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

internal sealed class ProjectFeaturesOptions
{
    public string? InstanceName { get; set; }
    public bool EnableCoverage { get; set; } = true;
    public bool EnableWorkOrderTrace { get; set; } = true;
}

internal sealed record ServiceFeatures(
    bool HistoryReadOnly,
    bool EditProfiles,
    bool PackageBodyEnabled,
    WorkOrderTraceOptions WorkOrderTrace,
    ProjectFeaturesOptions? ProjectFeatures = null);

internal sealed record WorkOrderTraceOptions(
    IReadOnlyDictionary<string, string> ChannelMappings,
    IReadOnlyDictionary<string, string> JournalTables,
    IReadOnlySet<string> IncomingChannels);

internal static class ServiceRegistration
{
    private static readonly string[] ReservedHistoryDatabases = ["amos", "amos_ii", "master", "model", "msdb", "tempdb"];

    public static ServiceFeatures AddAmsResolverServices(this WebApplicationBuilder builder)
    {
        builder.Host.UseWindowsService(options => options.ServiceName = "AMSResolver");
        builder.Services.AddOptions<MonitoringOptions>()
            .BindConfiguration("Monitoring")
            .Validate(o => o.PollSeconds is >= 10 and <= 86400 && o.QueryTimeoutSeconds is >= 1 and <= 120,
                      "Интервал опроса должен быть от 10 до 86400 секунд, тайм-аут SQL от 1 до 120 секунд.")
            .Validate(o => o.PendingMinutes is >= 1 and <= 1440, "Ожидание пакета должно составлять от 1 до 1440 минут.")
            .Validate(o => string.IsNullOrEmpty(o.TimeZoneId) || TimeZoneInfo.TryFindSystemTimeZoneById(o.TimeZoneId, out _),
                "Неизвестный часовой пояс Monitoring:TimeZoneId. Укажите идентификатор IANA.")
            .Validate(o => o.ChannelIds.All(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 100)
                && o.Directions.Values.All(d => d is "incoming" or "outgoing"),
                "Проверьте идентификаторы и направления каналов (incoming или outgoing).")
            .ValidateOnStart();

        var historyReadOnly = builder.Configuration.GetValue<bool>("History:ReadOnly");
        var sql = ConfigureAmosConnection(builder.Configuration, historyReadOnly);

        var profileDirectory = Path.GetFullPath(
            builder.Configuration["RouteProfiles:Directory"] ?? "Routes", AppContext.BaseDirectory);
        var stateDirectory = Path.Combine(profileDirectory, ".history");
        ReferenceCatalog.LoadFromDirectory(profileDirectory);

        var coverageRules = builder.Configuration.GetSection("CoverageRules").Get<CoverageRulesOptions>() ?? new();

        var editProfiles = builder.Configuration.GetValue<bool>("RouteProfiles:EnableEditing");
        var accessOptions = builder.Configuration.GetSection("AccessControl").Get<AccessControlOptions>() ?? new();
        if (!string.IsNullOrWhiteSpace(accessOptions.AdminApiKey) && accessOptions.AdminApiKey == accessOptions.OperatorApiKey)
            throw new InvalidOperationException("Для администратора и оператора нужны разные ключи.");
        builder.Services.AddSingleton(new AccessGuard(accessOptions, editProfiles));

        builder.Services.AddSingleton(new SqlMonitorSource(sql.ConnectionString));
        builder.Services.AddSingleton<IMonitorSource>(services => services.GetRequiredService<SqlMonitorSource>());
        builder.Services.AddSingleton(new SqlPilotSource(sql.ConnectionString));
        builder.Services.AddSingleton(new SqlPackageSource(sql.ConnectionString));
        builder.Services.AddSingleton(new SqlAnalyticsSource(sql.ConnectionString));
        builder.Services.AddSingleton(new SqlChannelDiagnosis(sql.ConnectionString));
        builder.Services.AddSingleton(new SqlMonthlyCoverage(sql.ConnectionString, profileDirectory, coverageRules));
        builder.Services.AddSingleton<SqlTelemetry>();
        builder.Services.AddSingleton<AnalyticsCache>();
        builder.Services.AddSingleton(new SqlGenerationSource(sql.ConnectionString,
            builder.Configuration.GetValue<bool>("Generation:BlocksOnUnresolvedPackages")));

        var historyConnection = ConfigureHistoryConnection(builder.Configuration, sql.InitialCatalog);
        builder.Services.AddSingleton(services =>
            new SqlHistoryStore(historyConnection, services.GetRequiredService<ILogger<SqlHistoryStore>>()));
        builder.Services.AddSingleton<IHistoryStore>(services => services.GetRequiredService<SqlHistoryStore>());
        builder.Services.AddSingleton(services =>
            new RouteProfiles(profileDirectory, services.GetRequiredService<SqlHistoryStore>()));
        builder.Services.AddSingleton(services =>
            new IncidentNotesStore(stateDirectory, services.GetRequiredService<SqlHistoryStore>()));
        builder.Services.AddSingleton(services => new OperatorAudit(stateDirectory, services.GetRequiredService<ILogger<OperatorAudit>>()));
        builder.Services.AddSingleton(new ResolvedErrorsStore(stateDirectory));

        var reminderMinutes = builder.Configuration.GetValue("Notifications:ReminderMinutes", 30);
        var configuredWindows = builder.Configuration.GetSection("Notifications:MaintenanceWindows")
            .Get<MaintenanceWindow[]>() ?? [];
        builder.Services.AddSingleton(services =>
            new NotificationRegistry(stateDirectory, reminderMinutes, configuredWindows,
                services.GetRequiredService<SqlHistoryStore>()));
        builder.Services.AddSingleton<MonitorState>();
        builder.Services.AddSingleton<DatagramServiceState>();

        RegisterBackgroundWorkers(builder, historyReadOnly);
        RegisterNotificationWorkers(builder, historyConnection);

        var workOrderTrace = new WorkOrderTraceOptions(
            new Dictionary<string, string>(
                builder.Configuration.GetSection("WorkOrderTrace:ChannelMappings").Get<Dictionary<string, string>>() ?? new(),
                StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, string>(
                builder.Configuration.GetSection("WorkOrderTrace:JournalTables").Get<Dictionary<string, string>>() ?? new(),
                StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(
                builder.Configuration.GetSection("WorkOrderTrace:IncomingChannels").Get<string[]>() ?? [],
                StringComparer.OrdinalIgnoreCase));

        var projectFeatures = builder.Configuration.GetSection("Features").Get<ProjectFeaturesOptions>() ?? new();

        return new ServiceFeatures(
            historyReadOnly,
            editProfiles,
            builder.Configuration.GetValue<bool>("PackageBody:Enabled"),
            workOrderTrace,
            projectFeatures);
    }

    private static SqlConnectionStringBuilder ConfigureAmosConnection(IConfiguration configuration, bool historyReadOnly)
    {
        var connectionString = historyReadOnly ? "" : configuration.GetConnectionString("Amos");
        if (!historyReadOnly && string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Amos before launching AMSResolver.");

        return new SqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "AMSResolver Service",
            PersistSecurityInfo = false
        };
    }

    private static string? ConfigureHistoryConnection(IConfiguration configuration, string amosCatalog)
    {
        var historySetting = configuration.GetConnectionString("History");
        if (string.IsNullOrWhiteSpace(historySetting))
            return null;

        var historySql = new SqlConnectionStringBuilder(historySetting)
        {
            ApplicationName = "AMSResolver History",
            PersistSecurityInfo = false,
            ConnectTimeout = 5
        };
        if (string.IsNullOrWhiteSpace(historySql.InitialCatalog) ||
            string.Equals(historySql.InitialCatalog, amosCatalog, StringComparison.OrdinalIgnoreCase) ||
            ReservedHistoryDatabases.Contains(historySql.InitialCatalog, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Configure a separate SQL database for history.");

        return historySql.ConnectionString;
    }

    private static void RegisterBackgroundWorkers(WebApplicationBuilder builder, bool historyReadOnly)
    {
        var datagramServiceName = builder.Configuration["Datagram:WindowsServiceName"]?.Trim();
        var datagramPollSeconds = builder.Configuration.GetValue("Datagram:PollSeconds", 30);
        var activityTimeoutSeconds = builder.Configuration.GetValue("Datagram:ActivityTimeoutSeconds", 0);

        if (datagramServiceName?.Length > 80 || datagramPollSeconds is < 5 or > 3600)
            throw new InvalidOperationException("Invalid Datagram service name or poll interval.");
        if (activityTimeoutSeconds != 0 && (string.IsNullOrEmpty(datagramServiceName) ||
            activityTimeoutSeconds <= datagramPollSeconds || activityTimeoutSeconds > 86400))
            throw new InvalidOperationException("M03 requires a Windows service name and a timeout longer than the poll interval, up to 86400 seconds.");

        if (historyReadOnly)
            return;

        builder.Services.AddHostedService<MonitorWorker>();
        builder.Services.AddHostedService<RouteMonitorWorker>();
        if (!string.IsNullOrEmpty(datagramServiceName))
            builder.Services.AddHostedService(services => new DatagramServiceWorker(
                datagramServiceName,
                datagramPollSeconds,
                services.GetRequiredService<DatagramServiceState>(),
                services.GetRequiredService<SqlHistoryStore>(),
                services.GetRequiredService<ILogger<DatagramServiceWorker>>(),
                activityTimeoutSeconds));
    }

    private static void RegisterNotificationWorkers(WebApplicationBuilder builder, string? historyConnection)
    {
        var queueDirectories = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        var testNotifications = builder.Configuration.GetSection("TestNotifications");
        var testDestinations = testNotifications.GetSection("Destinations").GetChildren().ToList();
        if (!string.IsNullOrWhiteSpace(testNotifications["Webhook"]))
            testDestinations.Add(testNotifications);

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
                services.GetRequiredService<ILogger<TestNotificationWorker>>(),
                registry: services.GetRequiredService<NotificationRegistry>()));
        }

        var notifications = builder.Configuration.GetSection("Notifications");
        if (!notifications.GetValue<bool>("Enabled"))
            return;

        var destinations = notifications.GetSection("Destinations").GetChildren().ToArray();
        if (historyConnection is null || destinations.Length == 0)
            throw new InvalidOperationException("Notifications require SQL history and at least one destination.");

        foreach (var destination in destinations)
        {
            var sourceId = notifications["SourceId"];
            var queueDirectory = destination["QueueDirectory"];
            var checkKey = destination["CheckKey"];
            if (!Uri.TryCreate(destination["Webhook"], UriKind.Absolute, out var webhook) ||
                webhook.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(webhook.UserInfo) ||
                string.IsNullOrWhiteSpace(sourceId) || sourceId.Length > 64 ||
                sourceId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') ||
                !DateTimeOffset.TryParse(destination["SinceUtc"], CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var since) ||
                checkKey?.Length > 160 || string.IsNullOrWhiteSpace(queueDirectory) ||
                !Path.IsPathFullyQualified(queueDirectory))
                throw new InvalidOperationException("Invalid notification destination configuration.");

            queueDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(queueDirectory));
            if (!queueDirectories.Add(queueDirectory))
                throw new InvalidOperationException("Each notification destination requires its own queue directory.");

            var activation = new NotificationActivation(sourceId, since.UtcDateTime);
            builder.Services.AddSingleton<IHostedService>(services => new TestNotificationWorker(
                services.GetRequiredService<SqlHistoryStore>(), webhook, string.IsNullOrWhiteSpace(checkKey) ? null : checkKey,
                queueDirectory, services.GetRequiredService<ILogger<TestNotificationWorker>>(), activation,
                services.GetRequiredService<NotificationRegistry>()));
        }
    }
}
