using System.Text.Json;

namespace AMSResolver.Service;

public sealed record IncidentNote(
    long IncidentId,
    string Status,
    string Author,
    string Comment,
    DateTimeOffset UpdatedAtUtc);

public sealed class IncidentNotesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "acknowledged", "investigating", "resolved_manually"
    };

    private readonly string path;
    private readonly SqlHistoryStore? historyStore;
    private readonly object gate = new();
    private Dictionary<long, IncidentNote> notes;
    private bool localStorageDamaged;
    private IReadOnlyDictionary<long, IncidentNote>? lastSqlNotes;

    public IncidentNotesStore(string storageDirectory, SqlHistoryStore? historyStore = null)
    {
        Directory.CreateDirectory(storageDirectory);
        path = Path.Combine(storageDirectory, "incident-notes.json");
        this.historyStore = historyStore;
        notes = Load();
    }

    public IReadOnlyDictionary<long, IncidentNote> ReadAll()
    {
        if (localStorageDamaged) throw new IOException("Файл комментариев повреждён.");
        var sqlNotes = historyStore is { Configured: true }
            ? historyStore.ReadIncidentNotesAsync(CancellationToken.None).GetAwaiter().GetResult()
            : null;
        lock (gate)
        {
            if (sqlNotes is not null) lastSqlNotes = sqlNotes;
            if (historyStore is { Configured: true } && lastSqlNotes is null && notes.Count == 0)
                throw new IOException("История комментариев недоступна.");
            return Merge(lastSqlNotes, notes);
        }
    }

    internal static Dictionary<long, IncidentNote> Merge(
        IReadOnlyDictionary<long, IncidentNote>? database, IReadOnlyDictionary<long, IncidentNote> local)
    {
        var result = database is null ? new Dictionary<long, IncidentNote>() : new(database);
        foreach (var (id, note) in local)
            if (!result.TryGetValue(id, out var saved) || note.UpdatedAtUtc > saved.UpdatedAtUtc)
                result[id] = note;
        return result;
    }

    public IncidentNote Save(long incidentId, string status, string author, string comment)
    {
        if (localStorageDamaged) throw new IOException("Файл комментариев повреждён.");
        if (incidentId <= 0)
            throw new InvalidDataException("Некорректный идентификатор инцидента.");
        var normalizedStatus = (status ?? "").Trim().ToLowerInvariant();
        if (!AllowedStatuses.Contains(normalizedStatus))
            throw new InvalidDataException("Недопустимый статус решения оператора.");
        var cleanAuthor = (author ?? "").Trim();
        if (string.IsNullOrEmpty(cleanAuthor) || cleanAuthor.Length > 80)
            throw new InvalidDataException("Укажите имя оператора (до 80 символов).");
        var cleanComment = (comment ?? "").Trim();
        if (string.IsNullOrEmpty(cleanComment) || cleanComment.Length > 500)
            throw new InvalidDataException("Укажите комментарий (до 500 символов).");

        var note = new IncidentNote(incidentId, normalizedStatus, cleanAuthor, cleanComment, DateTimeOffset.UtcNow);
        if (historyStore is { Configured: true })
        {
            if (historyStore.SaveIncidentNoteAsync(note, CancellationToken.None).GetAwaiter().GetResult())
                return note;
        }

        lock (gate)
        {
            var next = new Dictionary<long, IncidentNote>(notes) { [incidentId] = note };
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next.Values.OrderByDescending(n => n.UpdatedAtUtc).ToArray(), JsonOptions));
            File.Move(temp, path, overwrite: true);
            notes = next;
        }
        return note;
    }

    private Dictionary<long, IncidentNote> Load()
    {
        try
        {
            if (!File.Exists(path))
                return [];
            var items = JsonSerializer.Deserialize<IncidentNote[]>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException("Пустое содержимое файла комментариев.");
            return items.ToDictionary(item => item.IncidentId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NullReferenceException)
        {
            localStorageDamaged = true;
            return [];
        }
    }
}
