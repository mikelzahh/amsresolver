using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace AMSResolver.Service;

internal static class GenerationEndpoints
{
    public static WebApplication MapGenerationEndpoints(this WebApplication app, ServiceFeatures features)
    {
        var trace = features.WorkOrderTrace;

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
                (channel.Direction == "incoming" && trace.IncomingChannels.Any(configured => EndpointHelpers.SameChannel(configured, channel.ChannelId))))
                .Select(channel => (channel.ChannelId, Incoming: channel.Direction == "incoming")).ToArray();
            try
            {
                return Results.Ok(await source.TraceOrderAsync(wono, channels, trace.ChannelMappings, trace.JournalTables,
                    options.Value.QueryTimeoutSeconds, token));
            }
            catch (SqlException error)
            {
                return Results.Json(new { error = $"Не удалось прочитать наряд. Ошибка SQL Server ({error.Number})." }, statusCode: 503);
            }
        });

        app.MapGet("/api/generation/{channel}", async (string channel, MonitorState state, SqlGenerationSource source,
            IOptions<MonitoringOptions> options, HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (EndpointHelpers.ValidateOutgoingChannel(state, channel) is { } channelError)
                return channelError;
            try { return Results.Ok(await source.CaptureAsync(channel, options.Value.QueryTimeoutSeconds, token)); }
            catch (SqlException error) { return EndpointHelpers.GenerationUnavailable(error.Number); }
            catch (ArgumentException) { return Results.BadRequest(new { error = "Код канала не поддерживается." }); }
        });

        app.MapGet("/api/generation/{channel}/deliveries", async (string channel, string? afterId, string capturedAt,
            string launchAt, MonitorState state, SqlGenerationSource source, IOptions<MonitoringOptions> options,
            HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (EndpointHelpers.ValidateOutgoingChannel(state, channel) is { } channelError)
                return channelError;
            decimal? baseline = null;
            if (afterId is not null)
            {
                if (!decimal.TryParse(afterId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                    return Results.BadRequest(new { error = "Некорректный DeliveryID исходного снимка." });
                baseline = parsed;
            }
            if (!EndpointHelpers.TrySqlTime(capturedAt, out var captured) || !EndpointHelpers.TrySqlTime(launchAt, out var launch) || launch < captured)
                return Results.BadRequest(new { error = "Укажите время фактического запуска в часовом поясе SQL Server после исходного снимка." });
            try
            {
                return Results.Ok(await source.ObserveAsync(channel, baseline, captured, launch,
                    options.Value.QueryTimeoutSeconds, token));
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (SqlException error) { return EndpointHelpers.GenerationUnavailable(error.Number); }
        });

        return app;
    }
}
