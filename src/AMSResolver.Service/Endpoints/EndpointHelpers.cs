using System.Globalization;
using System.Net;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

internal static class EndpointHelpers
{
    public static bool IsSelected(MonitoringOptions options, string channel) => options.IncludesChannel(channel);

    public static bool SameChannel(string left, string right) => MonitoringOptions.SameChannel(left, right);

    public static IResult? ValidateChannelInCatalog(MonitorState state, string channel)
    {
        var snapshot = state.Read().Snapshot;
        if (snapshot is null)
            return Results.Json(new { error = "Каталог каналов пока недоступен. Снимок ещё не получен." }, statusCode: 503);
        if (!snapshot.Channels.Any(item => SameChannel(item.ChannelId, channel)))
            return Results.NotFound(new { error = "Канал отсутствует в каталоге проекта." });
        return null;
    }

    public static IResult? ValidateOutgoingChannel(MonitorState state, string channel)
    {
        var snapshot = state.Read().Snapshot;
        if (snapshot is null)
            return Results.Json(new { error = "Каталог каналов пока недоступен. Снимок ещё не получен." }, statusCode: 503);
        if (!snapshot.Channels.Any(item => item.Direction == "outgoing" && string.Equals(item.ChannelId, channel, StringComparison.Ordinal)))
            return Results.NotFound(new { error = "Исходящий канал отсутствует в каталоге проекта." });
        return null;
    }

    public static bool TrySqlTime(string value, out DateTime result) =>
        DateTime.TryParseExact(value,
            ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out result);

    public static bool TryParseMonth(string? value, out DateTime? start, out DateTime? end)
    {
        start = null;
        end = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!DateTime.TryParseExact(value.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        if (parsed.Year == 9999 && parsed.Month == 12) return false;
        start = new DateTime(parsed.Year, parsed.Month, 1);
        end = start.Value.AddMonths(1);
        return true;
    }

    public static IResult GenerationUnavailable(int code) =>
        Results.Json(new { error = $"Проверка генерации недоступна. Ошибка SQL Server ({code})." }, statusCode: 503);

    public static async Task<IResult> ReadHistoryAsync<T>(SqlHistoryStore history, Func<Task<IReadOnlyList<T>>> read)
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

    public static bool IsLocalProfileRequest(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        (context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1");
}

internal sealed record RouteSettingsUpdate(RouteProfiles.RouteEntry? Profile, string Revision, bool Create);
