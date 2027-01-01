using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AMSResolver.Service;

public sealed record RouteKeys(string? Package, string Order, string Event, string Item);
public sealed record RouteProfile(string Code, string ChannelId, string Name, string? ErrorElement,
    RouteKeys Keys, string Sql, string? RowsTable, RouteKeys SqlKeys, RouteQueueCheck? QueueCheck,
    string? FinalErrorSql, RouteRunCheck? RunCheck, RouteRunCheck? ScheduleCheck, string? ReconciliationSql);
public sealed record RouteQueueCheck(int ThresholdMinutes, string Sql);
public sealed record RouteRunCheck(int ThresholdMinutes, string Sql);
public sealed record RouteCatalog(IReadOnlyDictionary<string, RouteProfile> Routes, string? Error);

public sealed partial class RouteProfiles(string directory, SqlHistoryStore? historyStore = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly object gate = new();
    private RouteCatalog current = new(new Dictionary<string, RouteProfile>(), null);

    public RouteCatalog Read()
    {
        lock (gate)
        {
            try
            {
                var json = File.ReadAllText(Path.Combine(directory, "routes.json"));
                current = new(Validate(json), null);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                current = current with { Error = error is InvalidDataException ? error.Message :
                    "Файл профилей или SQL-шаблон не удалось прочитать. Используются последние доступные профили." };
            }
            return current;
        }
    }

    private Dictionary<string, RouteProfile> Validate(string json)
    {
        var entries = JsonSerializer.Deserialize<RouteEntry[]>(json, JsonOptions)
            ?? throw new InvalidDataException("Список профилей отсутствует.");
        var next = new Dictionary<string, RouteProfile>(StringComparer.OrdinalIgnoreCase);
        var sqlFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is null || !RouteCode().IsMatch(entry.Code ?? "") ||
                string.IsNullOrWhiteSpace(entry.ChannelId) || entry.ChannelId.Length > 100 ||
                string.IsNullOrWhiteSpace(entry.Name) || entry.Keys is null ||
                !SqlFileName().IsMatch(entry.QueryFile ?? "") ||
                entry.ErrorElement?.Length > 100)
                throw new InvalidDataException("Некорректные поля профиля маршрута.");

            Quote(entry.Keys.Order);
            Quote(entry.Keys.Event);
            Quote(entry.Keys.Item);
            if (entry.Keys.Package is not null)
                Quote(entry.Keys.Package);

            if (!sqlFiles.TryGetValue(entry.QueryFile!, out var sql))
            {
                sql = File.ReadAllText(Path.Combine(directory, entry.QueryFile!));
                sqlFiles.Add(entry.QueryFile!, sql);
            }
            if (string.IsNullOrWhiteSpace(sql))
                throw new InvalidDataException("SQL-файл профиля пуст.");

            string Expand(string template) => Placeholder().Replace(template, match => match.Groups[1].Value switch
            {
                "rowsTable" => $"{Quote(entry.RowsSchema)}.{Quote(entry.RowsTable)}",
                "packageKey" => Quote(entry.Keys.Package),
                "orderKey" => Quote(entry.Keys.Order),
                "eventKey" => Quote(entry.Keys.Event),
                "itemKey" => Quote(entry.Keys.Item),
                _ => throw new InvalidDataException("Неизвестный параметр в SQL-шаблоне.")
            });
            var expanded = Expand(sql);
            RouteQueueCheck? queueCheck = null;
            if (entry.QueueCheck is { } queue)
            {
                if (queue.ThresholdMinutes is < 1 or > 525600 ||
                    !SqlFileName().IsMatch(queue.QueryFile ?? ""))
                    throw new InvalidDataException("Некорректная настройка порога или SQL-файла M07.");
                var queueSql = Expand(File.ReadAllText(Path.Combine(directory, queue.QueryFile!)));
                if (string.IsNullOrWhiteSpace(queueSql) || queueSql.Contains("{{", StringComparison.Ordinal))
                    throw new InvalidDataException("Некорректный SQL-шаблон M07.");
                queueCheck = new(queue.ThresholdMinutes, queueSql);
            }
            if (expanded.Contains("{{", StringComparison.Ordinal))
                throw new InvalidDataException("Некорректный параметр в SQL-шаблоне.");

            var table = entry.RowsSchema is null && entry.RowsTable is null ? null :
                $"{Quote(entry.RowsSchema)}.{Quote(entry.RowsTable)}";
            var sqlKeys = new RouteKeys(entry.Keys.Package is null ? null : Quote(entry.Keys.Package),
                Quote(entry.Keys.Order), Quote(entry.Keys.Event), Quote(entry.Keys.Item));
            string? finalErrorSql = null;
            if (entry.FinalErrorCheck is { } finalError)
            {
                if (!SqlFileName().IsMatch(finalError.QueryFile ?? ""))
                    throw new InvalidDataException("Некорректный SQL-файл M06.");
                finalErrorSql = Expand(File.ReadAllText(Path.Combine(directory, finalError.QueryFile!)));
                if (string.IsNullOrWhiteSpace(finalErrorSql) || finalErrorSql.Contains("{{", StringComparison.Ordinal))
                    throw new InvalidDataException("Некорректный SQL-шаблон M06.");
            }
            RouteRunCheck? ReadRunCheck(QueueEntry? run, string rule)
            {
                if (run is null)
                    return null;
                if (run.ThresholdMinutes is < 1 or > 525600 ||
                    !SqlFileName().IsMatch(run.QueryFile ?? ""))
                    throw new InvalidDataException($"Некорректная настройка порога или SQL-файла {rule}.");
                var runSql = Expand(File.ReadAllText(Path.Combine(directory, run.QueryFile!)));
                if (string.IsNullOrWhiteSpace(runSql) || runSql.Contains("{{", StringComparison.Ordinal))
                    throw new InvalidDataException($"Некорректный SQL-шаблон {rule}.");
                return new(run.ThresholdMinutes, runSql);
            }
            string? reconciliationSql = null;
            if (entry.ReconciliationCheck is { } reconciliation)
            {
                if (!SqlFileName().IsMatch(reconciliation.QueryFile ?? ""))
                    throw new InvalidDataException("Некорректный SQL-файл M08.");
                reconciliationSql = Expand(File.ReadAllText(Path.Combine(directory, reconciliation.QueryFile!)));
                if (string.IsNullOrWhiteSpace(reconciliationSql) || reconciliationSql.Contains("{{", StringComparison.Ordinal))
                    throw new InvalidDataException("Некорректный SQL-шаблон M08.");
            }
            if (!next.TryAdd(entry.Code!, new(entry.Code!, entry.ChannelId, entry.Name,
                entry.ErrorElement, entry.Keys, expanded, table, sqlKeys, queueCheck, finalErrorSql,
                ReadRunCheck(entry.RunCheck, "M05"), ReadRunCheck(entry.ScheduleCheck, "M04"), reconciliationSql)))
                throw new InvalidDataException("Код маршрута указан дважды.");
        }
        return next;
    }

    public (RouteEntry[] Profiles, string Revision) ReadSettings()
    {
        lock (gate)
        {
            var json = File.ReadAllText(Path.Combine(directory, "routes.json"));
            return (JsonSerializer.Deserialize<RouteEntry[]>(json, JsonOptions)
                ?? throw new InvalidDataException("Список профилей отсутствует."), Revision(json));
        }
    }

    public RouteProfile BuildPreviewProfile(RouteEntry profile)
    {
        lock (gate)
        {
            var json = JsonSerializer.Serialize(new[] { profile }, JsonOptions);
            var validated = Validate(json);
            return validated.Values.First();
        }
    }

    public IReadOnlyList<ProfileAuditEntry> ReadHistory()
    {
        if (historyStore is { Configured: true })
        {
            var sqlAudit = historyStore.ReadProfileAuditAsync(CancellationToken.None).GetAwaiter().GetResult();
            if (sqlAudit is not null)
                return sqlAudit;
        }

        lock (gate)
        {
            var auditPath = Path.Combine(directory, ".history", "audit.json");
            if (!File.Exists(auditPath))
                return [];
            try
            {
                return JsonSerializer.Deserialize<ProfileAuditEntry[]>(File.ReadAllText(auditPath), JsonOptions) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public bool Rollback(string versionId, string author)
    {
        if (string.IsNullOrWhiteSpace(versionId) || versionId.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidDataException("Некорректный идентификатор версии.");

        lock (gate)
        {
            string? targetJson = null;
            if (historyStore is { Configured: true })
                targetJson = historyStore.ReadProfileSnapshotAsync(versionId, CancellationToken.None).GetAwaiter().GetResult();

            var historyDir = Path.Combine(directory, ".history");
            if (targetJson is null)
            {
                var snapshotPath = Path.Combine(historyDir, versionId + ".json");
                if (!File.Exists(snapshotPath))
                    return false;
                targetJson = File.ReadAllText(snapshotPath);
            }

            var validated = Validate(targetJson);
            var path = Path.Combine(directory, "routes.json");
            var previousJson = File.Exists(path) ? File.ReadAllText(path) : null;

            var temp = Path.Combine(directory, $".routes-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, targetJson);
                File.Replace(temp, path, null);
                current = new(validated, null);
                if (previousJson is not null)
                    RecordSnapshot(historyDir, previousJson, author, "rollback", versionId, $"Откат к версии {versionId}");
                return true;
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    public bool Save(RouteEntry profile, bool create, string revision, string? author = null)
    {
        lock (gate)
        {
            var path = Path.Combine(directory, "routes.json");
            var json = File.ReadAllText(path);
            if (Revision(json) != revision)
                return false;

            var entries = JsonSerializer.Deserialize<List<RouteEntry>>(json, JsonOptions)
                ?? throw new InvalidDataException("Список профилей отсутствует.");
            var index = entries.FindIndex(entry => string.Equals(entry?.Code, profile.Code, StringComparison.OrdinalIgnoreCase));
            if (create == (index >= 0))
                return false;
            if (create)
                entries.Add(profile);
            else
                entries[index] = profile;

            var updated = JsonSerializer.Serialize(entries, new JsonSerializerOptions(JsonOptions) { WriteIndented = true });
            var validated = Validate(updated);
            var temp = Path.Combine(directory, $".routes-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, updated);
                File.Replace(temp, path, null);
                current = new(validated, null);
                var historyDir = Path.Combine(directory, ".history");
                RecordSnapshot(historyDir, json, author ?? "Локальный администратор",
                    create ? "create" : "update", profile.Code ?? "",
                    create ? $"Создан профиль {profile.Code} · {profile.Name}" : $"Изменён профиль {profile.Code} · {profile.Name}");
                return true;
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    private void RecordSnapshot(string historyDir, string previousJson, string author, string action, string target, string summary)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var rev = Revision(previousJson)[..8];
            var versionId = $"{now:yyyyMMdd_HHmmss}_{rev}";
            var entry = new ProfileAuditEntry(versionId, now, author, action, target, summary, rev);

            if (historyStore is { Configured: true } &&
                historyStore.SaveProfileAuditAsync(entry, previousJson, CancellationToken.None).GetAwaiter().GetResult())
                return;

            Directory.CreateDirectory(historyDir);
            File.WriteAllText(Path.Combine(historyDir, versionId + ".json"), previousJson);

            var auditPath = Path.Combine(historyDir, "audit.json");
            var list = File.Exists(auditPath)
                ? JsonSerializer.Deserialize<List<ProfileAuditEntry>>(File.ReadAllText(auditPath), JsonOptions) ?? []
                : [];
            list.Insert(0, entry);
            if (list.Count > 50)
            {
                foreach (var old in list.Skip(50))
                {
                    var oldFile = Path.Combine(historyDir, old.VersionId + ".json");
                    if (File.Exists(oldFile)) File.Delete(oldFile);
                }
                list = list.Take(50).ToList();
            }
            var temp = auditPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, new JsonSerializerOptions(JsonOptions) { WriteIndented = true }));
            File.Move(temp, auditPath, overwrite: true);
        }
        catch
        {
            // Audit snapshot failure must not break saving validated routes.
        }
    }

    private static string Revision(string json) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));

    private static string Quote(string? value) =>
        Identifier().IsMatch(value ?? "") ? $"[{value}]" :
            throw new InvalidDataException("Некорректный SQL-идентификатор в профиле маршрута.");

    public sealed record RouteEntry(string? Code, string? ChannelId, string? Name, string? QueryFile,
        string? RowsSchema, string? RowsTable, string? ErrorElement, RouteKeys? Keys, QueueEntry? QueueCheck,
        FinalErrorEntry? FinalErrorCheck, QueueEntry? RunCheck, QueueEntry? ScheduleCheck,
        FinalErrorEntry? ReconciliationCheck);
    public sealed record QueueEntry(string? QueryFile, int ThresholdMinutes);
    public sealed record FinalErrorEntry(string? QueryFile);
    public sealed record ProfileAuditEntry(string VersionId, DateTimeOffset SavedAtUtc, string Author, string Action,
        string ProfileCode, string Summary, string Revision);

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,29}\z")]
    private static partial Regex RouteCode();
    [GeneratedRegex(@"\A[a-zA-Z0-9_-]+\.sql\z", RegexOptions.IgnoreCase)]
    private static partial Regex SqlFileName();
    [GeneratedRegex(@"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,127}\z")]
    private static partial Regex Identifier();
    [GeneratedRegex(@"\{\{([a-zA-Z]+)\}\}")]
    private static partial Regex Placeholder();
}
