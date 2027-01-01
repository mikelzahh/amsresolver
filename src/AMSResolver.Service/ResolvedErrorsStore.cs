using System.Text.Json;

namespace AMSResolver.Service;

public sealed record ResolvedErrorRecord(
    string Kind,
    string Id,
    string ChannelId,
    string? Comment,
    DateTimeOffset ResolvedAtUtc);

public sealed class ResolvedErrorsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HashSet<string> AllowedKinds = new(StringComparer.OrdinalIgnoreCase) { "package", "wearego" };

    private readonly string path;
    private readonly object gate = new();
    private Dictionary<string, ResolvedErrorRecord> records;
    public string? StorageError { get; private set; }

    public ResolvedErrorsStore(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        path = Path.Combine(storageDirectory, "resolved-errors.json");
        records = Load();
    }

    public static string MakeKey(string kind, string id) =>
        $"{kind.Trim().ToLowerInvariant()}:{id.Trim()}";

    public IReadOnlyDictionary<string, ResolvedErrorRecord> ReadAll()
    {
        lock (gate)
            return new Dictionary<string, ResolvedErrorRecord>(records, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsResolved(string kind, string id)
    {
        lock (gate)
            return records.ContainsKey(MakeKey(kind, id));
    }

    public ResolvedErrorRecord Resolve(string kind, string id, string? channelId, string? comment)
    {
        var normalizedKind = (kind ?? "").Trim().ToLowerInvariant();
        if (!AllowedKinds.Contains(normalizedKind))
            throw new InvalidDataException("Допустимы только типы package или wearego.");
        var cleanId = (id ?? "").Trim();
        if (string.IsNullOrEmpty(cleanId) || cleanId.Length > 40 || !cleanId.All(char.IsAsciiDigit))
            throw new InvalidDataException("Некорректный идентификатор записи.");
        var cleanChannel = (channelId ?? "").Trim();
        if (cleanChannel.Length > 100)
            cleanChannel = cleanChannel[..100];
        var cleanComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (cleanComment?.Length > 300)
            cleanComment = cleanComment[..300];

        var record = new ResolvedErrorRecord(normalizedKind, cleanId, cleanChannel, cleanComment, DateTimeOffset.UtcNow);
        lock (gate)
        {
            var next = new Dictionary<string, ResolvedErrorRecord>(records, records.Comparer) { [MakeKey(normalizedKind,cleanId)] = record };
            SaveLocked(next);
        }
        return record;
    }

    public bool Reopen(string kind, string id)
    {
        var key = MakeKey(kind ?? "", id ?? "");
        lock (gate)
        {
            var next = new Dictionary<string, ResolvedErrorRecord>(records, records.Comparer);
            if (!next.Remove(key))
                return false;
            SaveLocked(next);
            return true;
        }
    }

    private void SaveLocked(Dictionary<string, ResolvedErrorRecord> next)
    {
        if (StorageError is { } message) throw new IOException(message);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(
            next.Values.OrderByDescending(r => r.ResolvedAtUtc).ToArray(), JsonOptions));
        File.Move(temp, path, overwrite: true);
        records = next;
    }

    private Dictionary<string, ResolvedErrorRecord> Load()
    {
        try
        {
            if (!File.Exists(path))
                return new(StringComparer.OrdinalIgnoreCase);
            var items = JsonSerializer.Deserialize<ResolvedErrorRecord[]>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException("Пустое содержимое файла решений.");
            return items.ToDictionary(item => MakeKey(item.Kind, item.Id), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NullReferenceException)
        {
            StorageError = "Файл ручных решений не читается. Изменения заблокированы до восстановления.";
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }
}
