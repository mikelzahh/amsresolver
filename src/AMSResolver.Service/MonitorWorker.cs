using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

public sealed record ChannelCatalogEntry(
    string ChannelId,
    string Title,
    string? Direction = null,
    string? Contour = null,
    string? ContourDescription = null,
    string? Role = null,
    string[]? DependsOn = null);

public sealed class MonitoringOptions
{
    public int PendingMinutes { get; set; } = 5;
    public int AttentionDays { get; set; } = 30;
    public string? TimeZoneId { get; set; }
    public int PollSeconds { get; set; } = 120;
    public int QueryTimeoutSeconds { get; set; } = 20;
    public bool UseIncrementalBaseline { get; set; } = true;
    public int BaselineRefreshMinutes { get; set; } = 60;
    public bool UseDefaultCatalog { get; set; } = true;
    public string[] MovementEvidenceChannels { get; set; } = ["216_SPAREPARTLOG_GDP_TOIR"];
    public string[] ChannelIds { get; set; } = [];
    public Dictionary<string, string> Directions { get; set; } = new();
    public ChannelCatalogEntry[] ChannelCatalog { get; set; } = [];

    public bool IsCustomCatalog => ChannelCatalog.Length > 0 || !UseDefaultCatalog;

    public bool IncludesChannel(string channel) => ChannelIds.Length == 0 ||
        ChannelIds.Any(id => SameChannel(id.Trim(), channel));

    public static bool SameChannel(string left, string right) =>
        string.Equals(left.Replace('-', '_'), right.Replace('-', '_'), StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ChannelCatalogEntry> EffectiveCatalog() =>
        ChannelCatalog.Length > 0 ? ChannelCatalog : (UseDefaultCatalog ? DefaultCatalog : []);

    public static readonly ChannelCatalogEntry[] DefaultCatalog =
    [
        new("101_SOTRUDNIKI-ZUP-TOIR", "101 · Сотрудники (ЗУП → ТОиР)", "incoming", "ЗУП → ТОиР", "Кадровые справочники влияют на учёт исполнителей и выгрузку трудозатрат 220.", "document", ["102_RANK-ZUP-TOIR", "103_COMPANYSECTION-ZUP-TOIR"]),
        new("102_RANK-ZUP-TOIR", "102 · Должности (ЗУП → ТОиР)", "incoming", "ЗУП → ТОиР", "Кадровые справочники влияют на учёт исполнителей и выгрузку трудозатрат 220.", "reference"),
        new("103_COMPANYSECTION-ZUP-TOIR", "103 · Подразделения ЗУП (ЗУП → ТОиР)", "incoming", "ЗУП → ТОиР", "Кадровые справочники влияют на учёт исполнителей и выгрузку трудозатрат 220.", "reference"),
        new("201_COMPANY-GDP-TOIR", "201 · Организации (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference"),
        new("202_NOMENCLATURAVID-GDP-TOIR", "202 · Виды номенклатуры (1С → ТОиР)", "incoming"),
        new("203_NOMENCLATURAGROUP-GDP-TOIR", "203 · Группы номенклатуры (1С → ТОиР)", "incoming"),
        new("204_DEPARTMENTSECTION-GDP-TOIR", "204 · Подразделения (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference", ["201_COMPANY-GDP-TOIR"]),
        new("205_UNIT-GDP-TOIR", "205 · Единицы измерения (1С → ТОиР)", "incoming"),
        new("206_COMPONENTASSET-GDP-TOIR", "206 · Основные средства (1С → ТОиР)", "incoming"),
        new("207_COMPONENTEQUIPMENT-GDP-TOIR", "207 · Оборудование (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference", ["204_DEPARTMENTSECTION-GDP-TOIR"]),
        new("208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference"),
        new("209_LOCATION-GDP-TOIR", "209 · Склады и локации (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference", ["201_COMPANY-GDP-TOIR"]),
        new("210_USERS-GDP-TOIR", "210 · Пользователи (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference"),
        new("211_WORKSHIFT-GDP-TOIR", "211 · Рабочие смены (1С → ТОиР)", "incoming"),
        new("212_LIST-GDP-TOIR", "212 · Справочные списки (1С → ТОиР)", "incoming"),
        new("213_COMPANYSECTION-GDP-TOIR", "213 · Подразделения организаций (1С → ТОиР)", "incoming"),
        new("214_SPARELOCATION-GDP-TOIR", "214 · Места хранения ТМЦ (1С → ТОиР)", "incoming"),
        new("215_COMPONENTCONSTRUCTION-GDP-TOIR", "215 · Конструкции (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference", ["207_COMPONENTEQUIPMENT-GDP-TOIR"]),
        new("216_SPAREPARTLOG-GDP-TOIR", "216 · Движения ТМЦ (1С → ТОиР)", "incoming", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "reference", ["208_NOMENCLATURA-GDP-TOIR", "209_LOCATION-GDP-TOIR"]),
        new("217_WORKORDER-TOIR-GDP", "217 · Наряды (ТОиР → 1С)", "outgoing", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "document", ["204_DEPARTMENTSECTION-GDP-TOIR", "207_COMPONENTEQUIPMENT-GDP-TOIR", "209_LOCATION-GDP-TOIR", "210_USERS-GDP-TOIR", "215_COMPONENTCONSTRUCTION-GDP-TOIR"]),
        new("218_ORDERFORM-TOIR-GDP", "218 · Заявки на ТМЦ (ТОиР → 1С)", "outgoing", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "document", ["208_NOMENCLATURA-GDP-TOIR", "209_LOCATION-GDP-TOIR", "217_WORKORDER-TOIR-GDP"]),
        new("219_TMCUSED-TOIR-GDP", "219 · Списания ТМЦ (ТОиР → 1С)", "outgoing", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "document", ["208_NOMENCLATURA-GDP-TOIR", "216_SPAREPARTLOG-GDP-TOIR", "217_WORKORDER-TOIR-GDP"]),
        new("220_LOGDISCIPLINE-TOIR-GDP", "220 · Трудозатраты (ТОиР → 1С)", "outgoing", "ТОиР ↔ 1С УПП (ГДП)", "Справочники из 1С формируют основу для исходящих нарядов, заявок, списаний ТМЦ и трудозатрат.", "document", ["101_SOTRUDNIKI-ZUP-TOIR", "217_WORKORDER-TOIR-GDP"]),
        new("221_ORDERFORMSTATUS_GDP_TOIR", "221 · Статусы заявок (1С → ТОиР)", "incoming"),
        new("222_CHARACTERISTICTMC_GDP_TOIR", "222 · Характеристики ТМЦ (1С → ТОиР)", "incoming"),
        new("223_QUALITYTMC_GDP_TOIR", "223 · Качество ТМЦ (1С → ТОиР)", "incoming"),
        new("301_HOURS-MES-TOIR", "301 · Наработка (MES → ТОиР)", "incoming", "АЛТАН ↔ ТОиР и MES / АСД", "Связанные обмены по оборудованию, сменным отчётам, наработке и планам.", "document", ["207_COMPONENTEQUIPMENT-GDP-TOIR"]),
        new("401_PLAN-TOIR-ASD", "401 · Планы ТОиР (ТОиР → АСД)", "outgoing", "АЛТАН ↔ ТОиР и MES / АСД", "Связанные обмены по оборудованию, сменным отчётам, наработке и планам.", "document", ["207_COMPONENTEQUIPMENT-GDP-TOIR"]),
        new("501_EQUIPMENT-TOIR-ALTAN", "501 · Оборудование (ТОиР → АЛТАН)", "outgoing", "АЛТАН ↔ ТОиР и MES / АСД", "Связанные обмены по оборудованию, сменным отчётам, наработке и планам.", "document", ["207_COMPONENTEQUIPMENT-GDP-TOIR"]),
        new("502_WORKORDER-TOIR-ALTAN", "502 · Наряды (ТОиР → АЛТАН)", "outgoing", "АЛТАН ↔ ТОиР и MES / АСД", "Связанные обмены по оборудованию, сменным отчётам, наработке и планам.", "document", ["501_EQUIPMENT-TOIR-ALTAN"]),
        new("503_WORKSHIFTREPORT-ALTAN-TOIR", "503 · Сменные отчёты (АЛТАН → ТОиР)", "incoming", "АЛТАН ↔ ТОиР и MES / АСД", "Связанные обмены по оборудованию, сменным отчётам, наработке и планам.", "document", ["502_WORKORDER-TOIR-ALTAN"]),
        new("504_WORKSHIFTREPORTSTATUS-ALTAN-TOIR", "504 · Статусы сменных отчётов (АЛТАН → ТОиР)", "incoming", "АЛТАН ↔ ТОиР и MES / АСД", "Связанные обмены по оборудованию, сменным отчётам, наработке и планам.", "document", ["503_WORKSHIFTREPORT-ALTAN-TOIR"]),
    ];
}

public sealed record ChannelMetrics(
    string ChannelId,
    bool InCatalog,
    bool? IsDisabled,
    bool ConfigurationConflict,
    string? Direction,
    string? DirectionSource,
    bool HasFilter,
    long Packages,
    long Launched,
    long Completed,
    long PackageErrors,
    long IntakeErrors,
    DateTime? LastPackageAt,
    long UnresolvedPackageErrors = 0,
    long PendingPackages = 0,
    DateTime? LastCompletedAt = null,
    long DayPackages = 0,
    long DayPackageErrors = 0,
    long DayIntakeErrors = 0,
    long MonthPackages = 0,
    long MonthPackageErrors = 0,
    long MonthIntakeErrors = 0,
    string HealthStatus = ChannelHealth.Unknown,
    string HealthLabel = "Нет данных",
    long RecentPackages = 0,
    long RecentPackageErrors = 0,
    long RecentIntakeErrors = 0)
{
    public long UnresolvedIntakeErrors { get; init; }
    public bool RetryCheckIncomplete { get; init; }
    public bool NeedsAttention => HealthStatus is ChannelHealth.Error or ChannelHealth.Warn;
    public int Severity => HealthStatus switch { ChannelHealth.Error => 4, ChannelHealth.Warn when ConfigurationConflict => 3,
        ChannelHealth.Warn => 2, ChannelHealth.Disabled => 0, _ => 1 };
    public string HealthRule => ConfigurationConflict ? "configuration" : HealthStatus switch
    {
        ChannelHealth.Warn => "pending", ChannelHealth.Error => "open-errors", ChannelHealth.Ok => "completed",
        ChannelHealth.Disabled => "disabled", _ => "no-evidence"
    };
    public DateTime? FirstOpenErrorAt => ActivePackageErrorRefs.Concat(ActiveIntakeErrorRefs)
        .Where(r => r.InAttentionWindow)
        .Select(r => (DateTime?)r.Created).Min();
    public IReadOnlyList<string> PendingIds { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ActiveErrorRef> ActivePackageErrorRefs { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<ActiveErrorRef> ActiveIntakeErrorRefs { get; init; } = [];
}

public sealed record ActiveErrorRef(string Id, bool InDay, bool InMonth, DateTime Created = default, bool InAttentionWindow = true);

public sealed record ChannelSnapshot(DateTimeOffset CapturedAt, long DurationMs,
    IReadOnlyList<ChannelMetrics> Channels, long UnmappedIntakeErrors, DateTimeOffset? SqlNow = null, int PendingMinutes = 5);

public sealed record PollState(ChannelSnapshot? Snapshot, DateTimeOffset? LastAttempt,
    int ConsecutiveFailures, string? Error);

public sealed class MonitorState
{
    private PollState current = new(null, null, 0, null);

    public PollState Read() => Volatile.Read(ref current);
    public void Succeeded(ChannelSnapshot snapshot) =>
        Volatile.Write(ref current, new(snapshot, snapshot.CapturedAt, 0, null));
    public void Failed(DateTimeOffset now, string error)
    {
        var before = Read();
        Volatile.Write(ref current, new(before.Snapshot, now, before.ConsecutiveFailures + 1, error));
    }
}

public sealed class MonitorWorker(
    IMonitorSource source, MonitorState state, IOptions<MonitoringOptions> options,
    IHistoryStore history, SqlTelemetry telemetry, ILogger<MonitorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var snapshot = await source.ReadAsync(options.Value, stoppingToken);
                telemetry.Record("snapshot", snapshot.DurationMs);
                state.Succeeded(snapshot);
                await history.RecordAsync(new("sql-source", "M01", true), stoppingToken);
                await history.RecordAsync(new("journal", "M09", true), stoppingToken);
                logger.LogInformation("SQL poll loaded {Channels} channels in {Duration} ms",
                    snapshot.Channels.Count, snapshot.DurationMs);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (SourceConnectionException error)
            {
                var message = $"Ошибка подключения к SQL Server ({error.SqlNumber}).";
                telemetry.Record("snapshot", watch.ElapsedMilliseconds, message);
                state.Failed(DateTimeOffset.UtcNow, message);
                logger.LogWarning("{Message}", message);
                await history.RecordAsync(new("sql-source", "M01", false, message), stoppingToken);
            }
            catch (Exception error)
            {
                var message = error is SqlException sql
                    ? $"Ошибка SQL-проверки журнала ({sql.Number})."
                    : "Ошибка обработки результата проверки журнала.";
                telemetry.Record("snapshot", watch.ElapsedMilliseconds, message);
                state.Failed(DateTimeOffset.UtcNow, message);
                logger.LogWarning("{Message}", message);
                await history.RecordAsync(new("sql-source", "M01", true), stoppingToken);
                await history.RecordAsync(new("journal", "M09", false, message), stoppingToken);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(options.Value.PollSeconds), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
