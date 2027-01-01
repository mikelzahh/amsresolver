using System.Text.Json;

namespace AMSResolver.Service;

internal sealed record OperatorEvent(DateTimeOffset At, string Role, string Action, string ObjectId, string? Actor = null);

// One file per change. No note text, request headers, packet content or connection details.
// An uncommitted file indicates an interrupted operation and requires reconciliation.
internal sealed class OperatorAudit
{
    private readonly string root;
    private readonly ILogger<OperatorAudit> logger;
    private readonly object gate = new();

    public OperatorAudit(string directory, ILogger<OperatorAudit> logger)
    {
        root = Path.Combine(directory, "activity");
        this.logger = logger;
        ReconcilePendingOnStartup();
    }

    internal int PendingCount()
    {
        if (!Directory.Exists(root)) return 0;
        try { return Directory.EnumerateFiles(root, "*.pending", SearchOption.AllDirectories).Count(); }
        catch { return 0; }
    }

    private void ReconcilePendingOnStartup()
    {
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var pending in Directory.EnumerateFiles(root, "*.pending", SearchOption.AllDirectories).ToArray())
            {
                var recovered = Path.ChangeExtension(pending, ".recovered.json");
                try
                {
                    File.Move(pending, recovered, overwrite: true);
                    logger.LogWarning("Recovered interrupted operator audit entry: {File}", Path.GetFileName(recovered));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Pending operator audit entry remains unfinalized: {File}", Path.GetFileName(pending));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not scan operator audit directory on startup ({Type}).", ex.GetType().Name);
        }
    }

    internal T Record<T>(string kind, string id, string action, AccessRole role, Func<T> commit, string? actor = null)
    {
        if (kind is not ("incident" or "package" or "wearego") || id.Length is 0 or > 40 || !id.All(char.IsAsciiDigit))
            throw new InvalidDataException("Проверьте тип объекта и его номер.");
        if (action is not ("acknowledged" or "investigating" or "resolved_manually" or "close" or "reopen"))
            throw new InvalidDataException("Неизвестное действие оператора.");
        lock (gate)
        {
            var folder = Path.Combine(root, kind, id);
            Directory.CreateDirectory(folder);
            var cleanActor = string.IsNullOrWhiteSpace(actor) ? null : actor.Trim();
            if (cleanActor?.Length > 80) cleanActor = cleanActor[..80];
            var entry = new OperatorEvent(DateTimeOffset.UtcNow, role.ToString().ToLowerInvariant(), action, id, cleanActor);
            var file = Path.Combine(folder, $"{entry.At.UtcTicks:D19}-{Guid.NewGuid():N}");
            File.WriteAllText(file + ".pending", JsonSerializer.Serialize(entry));
            T result;
            try { result = commit(); }
            catch
            {
                Finish(file, ".failed");
                throw;
            }
            Finish(file, result is false ? ".unchanged" : ".json");
            return result;
        }
    }

    private void Finish(string file, string suffix)
    {
        try { File.Move(file + ".pending", file + suffix); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Preserve the pending entry for recovery. The operation has already returned its result.
            logger.LogError("Operator audit could not finalize event {EventFile} ({ErrorType}).",
                Path.GetFileName(file), error.GetType().Name);
        }
    }

    internal OperatorEvent[] Read(long id)
    {
        var folder = Path.Combine(root, "incident", id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.json")
            .OrderDescending(StringComparer.Ordinal)
            .Take(100)
            .Select(f => JsonSerializer.Deserialize<OperatorEvent>(File.ReadAllText(f)) ?? throw new InvalidDataException())
            .ToArray();
    }
}
