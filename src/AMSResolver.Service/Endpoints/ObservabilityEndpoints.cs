using System.Globalization;
using System.Text;

namespace AMSResolver.Service;

internal static class ObservabilityEndpoints
{
    public static WebApplication MapObservabilityEndpoints(this WebApplication app, ServiceFeatures features)
    {
        app.MapGet("/healthz", (MonitorState state, DatagramServiceState datagram, ResolvedErrorsStore resolvedStore,
            OperatorAudit audit, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var poll = state.Read();
            var dg = datagram.Read();
            var storageHealthy = resolvedStore.StorageError is null;
            var sqlHealthy = features.HistoryReadOnly || (poll.Error is null && poll.ConsecutiveFailures == 0);
            var criticalFailure = !storageHealthy || (!features.HistoryReadOnly && poll.ConsecutiveFailures >= 3);
            var status = criticalFailure ? "unhealthy"
                : (!sqlHealthy || dg.State == "stopped") ? "degraded"
                : "healthy";

            return Results.Json(new
            {
                status,
                version = BuildInfo.Version,
                commit = BuildInfo.Commit,
                uptimeSeconds = Math.Max(0, (long)(DateTimeOffset.UtcNow - BuildInfo.StartedAtUtc).TotalSeconds),
                sourcePollingEnabled = !features.HistoryReadOnly,
                sqlConnected = features.HistoryReadOnly ? (bool?)null : (poll.Snapshot is not null && poll.Error is null),
                consecutiveSqlFailures = poll.ConsecutiveFailures,
                datagramState = dg.State,
                storageHealthy,
                pendingAuditEvents = audit.PendingCount()
            }, statusCode: criticalFailure ? 503 : 200);
        });

        app.MapGet("/metrics", (MonitorState state, DatagramServiceState datagram, ResolvedErrorsStore resolvedStore,
            OperatorAudit audit, SqlTelemetry telemetry, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var poll = state.Read();
            var dg = datagram.Read();
            var manual = resolvedStore.StorageError is null
                ? resolvedStore.ReadAll()
                : new Dictionary<string, ResolvedErrorRecord>();
            var channels = poll.Snapshot?.Channels.Select(ch => Journal.Project(ch, manual)).ToArray() ?? [];

            var sb = new StringBuilder(2048);
            var inv = CultureInfo.InvariantCulture;

            sb.AppendLine("# HELP amsresolver_build_info Build version metadata.");
            sb.AppendLine("# TYPE amsresolver_build_info gauge");
            sb.AppendLine($"amsresolver_build_info{{version=\"{Escape(BuildInfo.Version)}\",commit=\"{Escape(BuildInfo.Commit ?? "local")}\"}} 1");

            var uptime = Math.Max(0, (long)(DateTimeOffset.UtcNow - BuildInfo.StartedAtUtc).TotalSeconds);
            sb.AppendLine("# HELP amsresolver_uptime_seconds Process uptime in seconds.");
            sb.AppendLine("# TYPE amsresolver_uptime_seconds gauge");
            sb.AppendLine($"amsresolver_uptime_seconds {uptime.ToString(inv)}");

            var sqlUp = !features.HistoryReadOnly && poll.Snapshot is not null && poll.Error is null ? 1 : 0;
            sb.AppendLine("# HELP amsresolver_sql_up Whether the last AMOS SQL poll succeeded (1 = up, 0 = down or disabled).");
            sb.AppendLine("# TYPE amsresolver_sql_up gauge");
            sb.AppendLine($"amsresolver_sql_up {sqlUp}");

            sb.AppendLine("# HELP amsresolver_poll_consecutive_failures Number of consecutive AMOS SQL polling failures.");
            sb.AppendLine("# TYPE amsresolver_poll_consecutive_failures gauge");
            sb.AppendLine($"amsresolver_poll_consecutive_failures {poll.ConsecutiveFailures.ToString(inv)}");

            sb.AppendLine("# HELP amsresolver_audit_pending_files Number of unfinalized operator audit pending files.");
            sb.AppendLine("# TYPE amsresolver_audit_pending_files gauge");
            sb.AppendLine($"amsresolver_audit_pending_files {audit.PendingCount().ToString(inv)}");

            var dgUp = dg.State == "running" ? 1 : 0;
            sb.AppendLine("# HELP amsresolver_datagram_running Whether the Datagram Windows service is running (1 = running, 0 = other).");
            sb.AppendLine("# TYPE amsresolver_datagram_running gauge");
            sb.AppendLine($"amsresolver_datagram_running {dgUp}");

            sb.AppendLine("# HELP amsresolver_channels_total Total monitored channels in snapshot.");
            sb.AppendLine("# TYPE amsresolver_channels_total gauge");
            sb.AppendLine($"amsresolver_channels_total {channels.Length.ToString(inv)}");

            sb.AppendLine("# HELP amsresolver_channels_by_health Number of channels grouped by health status.");
            sb.AppendLine("# TYPE amsresolver_channels_by_health gauge");
            foreach (var status in new[] { ChannelHealth.Ok, ChannelHealth.Warn, ChannelHealth.Error, ChannelHealth.Disabled, ChannelHealth.Unknown })
            {
                var count = channels.Count(c => c.HealthStatus == status);
                sb.AppendLine($"amsresolver_channels_by_health{{status=\"{status}\"}} {count.ToString(inv)}");
            }

            var openPkgErrors = channels.Sum(c => c.RecentPackageErrors);
            var openIntakeErrors = channels.Sum(c => c.RecentIntakeErrors);
            var pendingPkgs = channels.Sum(c => c.PendingPackages);

            sb.AppendLine("# HELP amsresolver_open_package_errors_total Open unresolved package errors across all channels.");
            sb.AppendLine("# TYPE amsresolver_open_package_errors_total gauge");
            sb.AppendLine($"amsresolver_open_package_errors_total {openPkgErrors.ToString(inv)}");

            sb.AppendLine("# HELP amsresolver_open_intake_errors_total Open unresolved DeliveryWeAreGo intake errors across all channels.");
            sb.AppendLine("# TYPE amsresolver_open_intake_errors_total gauge");
            sb.AppendLine($"amsresolver_open_intake_errors_total {openIntakeErrors.ToString(inv)}");

            sb.AppendLine("# HELP amsresolver_pending_packages_total Live queued packages waiting behind head of queue.");
            sb.AppendLine("# TYPE amsresolver_pending_packages_total gauge");
            sb.AppendLine($"amsresolver_pending_packages_total {pendingPkgs.ToString(inv)}");

            var telem = telemetry.Read();
            sb.AppendLine("# HELP amsresolver_sql_query_p95_ms 95th percentile SQL query duration in milliseconds.");
            sb.AppendLine("# TYPE amsresolver_sql_query_p95_ms gauge");
            foreach (var op in telem.Operations)
                sb.AppendLine($"amsresolver_sql_query_p95_ms{{operation=\"{Escape(op.Operation)}\"}} {op.P95Ms.ToString(inv)}");

            sb.AppendLine("# HELP amsresolver_sql_query_errors_total Total SQL query failures by operation.");
            sb.AppendLine("# TYPE amsresolver_sql_query_errors_total counter");
            foreach (var op in telem.Operations)
                sb.AppendLine($"amsresolver_sql_query_errors_total{{operation=\"{Escape(op.Operation)}\"}} {op.ErrorCount.ToString(inv)}");

            return Results.Text(sb.ToString(), "text/plain; version=0.0.4; charset=utf-8");
        });

        return app;
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal)
             .Replace("\n", " ", StringComparison.Ordinal);
}
