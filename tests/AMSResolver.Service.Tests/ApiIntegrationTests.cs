using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AMSResolver.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class ApiIntegrationTests(Xunit.Abstractions.ITestOutputHelper log) : IAsyncLifetime
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "amsr-api-tests-" + Guid.NewGuid().ToString("N"));
    private WebApplication? app;
    private HttpClient? client;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "test.sql"), "SELECT 1");
        File.WriteAllText(Path.Combine(tempDir, "routes.json"), """
            [
              {
                "code": "217",
                "channelId": "217_WORKORDER-TOIR-GDP",
                "name": "Наряды",
                "queryFile": "test.sql",
                "rowsSchema": "web",
                "rowsTable": "T217",
                "errorElement": "ErrText",
                "keys": { "package": "DeliveryID", "order": "wono", "event": "entityID", "item": "itemID" }
              }
            ]
            """);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            Args = ["--urls", "http://127.0.0.1:0"]
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration["urls"] = "http://127.0.0.1:0";
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:Enabled"] = "false",
            ["ConnectionStrings:History"] = "",
            ["History:ReadOnly"] = "true",
            ["RouteProfiles:Directory"] = tempDir,
            ["RouteProfiles:EnableEditing"] = "true",
            ["AccessControl:AllowLocalWithoutKey"] = "true",
            ["Datagram:WindowsServiceName"] = "",
        });

        var features = builder.AddAmsResolverServices();
        app = builder.Build();
        app.UseResolverSafety();
        app.MapGet("/api/fault-test", (Func<IResult>)(() => throw new InvalidOperationException("internal-test-marker")));
        app.MapObservabilityEndpoints(features);
        app.MapMonitoringEndpoints(features);
        app.MapRouteEndpoints(features);
        app.MapPackageEndpoints(features);
        app.MapGenerationEndpoints(features);
        app.MapAnalyticsEndpoints(features);

        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        client = new HttpClient { BaseAddress = new Uri(addresses.First()) };
    }

    public async Task DisposeAsync()
    {
        client?.Dispose();
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public async Task StatusEndpoint_ReturnsAccessAndDisabledPolling()
    {
        var response = await client!.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("sourcePollingEnabled").GetBoolean());
        Assert.Equal("admin", doc.RootElement.GetProperty("access").GetProperty("role").GetString());
        Assert.True(doc.RootElement.TryGetProperty("datagram", out _));
        Assert.True(doc.RootElement.GetProperty("pollSeconds").GetInt32() >= 10);
        Assert.True(doc.RootElement.TryGetProperty("openIncidentsCount", out _));
    }

    [Fact]
    public async Task ApiReadsLastSnapshotDuringAnOutageAndRecovers()
    {
        var monitor = app!.Services.GetRequiredService<MonitorState>();
        var now = DateTimeOffset.UtcNow;
        monitor.Succeeded(new(now.AddHours(-2), 0, [], 0));
        using var stale = JsonDocument.Parse(await client!.GetStringAsync("/api/status"));
        Assert.True(stale.RootElement.GetProperty("isStale").GetBoolean());
        monitor.Failed(now, "offline");
        using var down = JsonDocument.Parse(await client.GetStringAsync("/api/status"));
        Assert.Equal(1, down.RootElement.GetProperty("consecutiveFailures").GetInt32());
        monitor.Succeeded(new(now, 0, [], 0));
        foreach (var endpoint in new[] {"/api/status","/api/channel-catalog"})
        {
            _ = await client.GetStringAsync(endpoint);
            var samples = new List<double>();
            for(var i=0;i<30;i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var body = await client.GetStringAsync(endpoint);
                samples.Add(watch.Elapsed.TotalMilliseconds);
                using var result = JsonDocument.Parse(body);
                if (endpoint == "/api/status") Assert.False(result.RootElement.GetProperty("isStale").GetBoolean());
                else Assert.True(result.RootElement.GetArrayLength() >= 20);
            }
            samples.Sort();
            log.WriteLine("{0} 30 warm reads, p50={1:F3} ms, p95={2:F3} ms, max={3:F3} ms",
                endpoint,samples[14],samples[28],samples[^1]);
        }
    }

    [Fact]
    public async Task StoredSnapshotWithFiveHundredChannels()
    {
        // Separate loopback host. Use the same monitoring handlers against a seeded state.
        // No service registration with a source connection and no polling workers.
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration["urls"] = "http://127.0.0.1:0";
        builder.Configuration["History:ReadOnly"] = "true";
        builder.Configuration["RouteProfiles:Directory"] = tempDir;
        var features = builder.AddAmsResolverServices();
        await using var host = builder.Build();
        host.UseResolverSafety();
        host.MapMonitoringEndpoints(features with { HistoryReadOnly = false });
        var now = DateTimeOffset.UtcNow;
        var channels = Enumerable.Range(1,500).Select(i => new ChannelMetrics(
            i + "_TEST", true, false, false, "incoming", "catalog", true, 5, 5, 5, 0, 0, now.DateTime,
            LastCompletedAt: now.DateTime, HealthStatus: ChannelHealth.Ok, HealthLabel: "В норме")).ToArray();
        host.Services.GetRequiredService<MonitorState>().Succeeded(new(now,1,channels,0,now));
        await host.StartAsync();
        try
        {
            var url = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            _ = await http.GetByteArrayAsync("/api/channels");
            var samples = new List<double>();
            var bytes = 0;
            for (var i=0; i<30; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var body = await http.GetByteArrayAsync("/api/channels");
                samples.Add(watch.Elapsed.TotalMilliseconds);
                bytes = body.Length;
                using var result = JsonDocument.Parse(body);
                var rows = result.RootElement.GetProperty("snapshot").GetProperty("channels");
                Assert.Equal(500,rows.GetArrayLength());
                Assert.Equal("500_TEST",rows[499].GetProperty("channelId").GetString());
                Assert.False(rows[0].TryGetProperty("activePackageErrorRefs",out _));
            }
            samples.Sort();
            log.WriteLine("/api/channels {0} bytes, 30 warm reads, p50={1:F3} ms, p95={2:F3} ms, max={3:F3} ms",
                bytes,samples[14],samples[28],samples[^1]);
        }
        finally { await host.StopAsync(); }
    }

    [Fact]
    public async Task ChannelCatalog_ReturnsRealChannelsWithoutDemoEntries()
    {
        var response = await client!.GetAsync("/api/channel-catalog");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.GetArrayLength() >= 20);
        Assert.DoesNotContain("101_ORGANIZATION", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IncidentNote_RequiresEditHeader_AndPersistsWhenProvided()
    {
        var forbidden = await client!.PutAsJsonAsync("/api/incidents/101/note", new
        {
            status = "acknowledged",
            author = "Tester",
            comment = "Should fail without header"
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var req = new HttpRequestMessage(HttpMethod.Put, "/api/incidents/101/note")
        {
            Content = JsonContent.Create(new
            {
                status = "investigating",
                author = "Иванов",
                comment = "Проверяем заявку"
            })
        };
        req.Headers.Add(AccessGuard.EditHeader, "1");
        var ok = await client!.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var notesJson = await client!.GetStringAsync("/api/incidents/notes");
        using var doc = JsonDocument.Parse(notesJson);
        Assert.True(doc.RootElement.TryGetProperty("101", out var note));
        Assert.Equal("Иванов", note.GetProperty("author").GetString());
        var audit = await client.GetStringAsync("/api/incidents/101/activity");
        Assert.Contains("investigating",audit);
        Assert.DoesNotContain("Проверяем заявку",audit);
        Assert.Single(app!.Services.GetRequiredService<OperatorAudit>().Read(101));
    }

    [Fact]
    public async Task MaintenanceWindows_CreateListAndDelete()
    {
        var start = DateTimeOffset.UtcNow.AddHours(1);
        var end = start.AddHours(2);
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/maintenance-windows")
        {
            Content = JsonContent.Create(new { name = "Регламент тест", startUtc = start, endUtc = end })
        };
        createReq.Headers.Add(AccessGuard.EditHeader, "1");
        var created = await client!.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        using var createdDoc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdDoc.RootElement.GetProperty("id").GetString()!;

        var statusJson = await client.GetStringAsync("/api/notifications/status");
        Assert.Contains(id, statusJson, StringComparison.Ordinal);

        using var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/maintenance-windows/{id}");
        deleteReq.Headers.Add(AccessGuard.EditHeader, "1");
        var deleted = await client!.SendAsync(deleteReq);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task RouteSettingsHistory_ReturnsOk()
    {
        var response = await client!.GetAsync("/api/route-settings/history");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DeliveryErrorResolve_RequiresEditHeader_AndPersistsAndReopens()
    {
        var forbidden = await client!.PostAsJsonAsync("/api/delivery-errors/resolve", new
        {
            kind = "wearego",
            id = "1000000267",
            channelId = "219_TMCUSED_TOIR_GDP"
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var resolveReq = new HttpRequestMessage(HttpMethod.Post, "/api/delivery-errors/resolve")
        {
            Content = JsonContent.Create(new
            {
                kind = "wearego",
                id = "1000000267",
                channelId = "219_TMCUSED_TOIR_GDP",
                comment = "Исправлено повторной отправкой"
            })
        };
        resolveReq.Headers.Add(AccessGuard.EditHeader, "1");
        var resolved = await client!.SendAsync(resolveReq);
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);

        using var reopenReq = new HttpRequestMessage(HttpMethod.Delete, "/api/delivery-errors/resolve/wearego/1000000267");
        reopenReq.Headers.Add(AccessGuard.EditHeader, "1");
        var reopened = await client!.SendAsync(reopenReq);
        Assert.Equal(HttpStatusCode.NoContent, reopened.StatusCode);
    }
    [Fact]
    public void DamagedResolutionAndNoteFilesCannotBeOverwritten()
    {
        const string broken = "{incomplete";
        var directory = Path.Combine(tempDir, "damaged");
        Directory.CreateDirectory(directory);
        var resolutionsPath = Path.Combine(directory, "resolved-errors.json");
        var notesPath = Path.Combine(directory, "incident-notes.json");
        File.WriteAllText(resolutionsPath, broken);
        File.WriteAllText(notesPath, broken);
        var resolutions = new ResolvedErrorsStore(directory);
        var notes = new IncidentNotesStore(directory);
        Assert.NotNull(resolutions.StorageError);
        Assert.Throws<IOException>(() => resolutions.Resolve("package", "1", null, null));
        Assert.Throws<IOException>(() => notes.Save(1, "investigating", "Operator", "Test"));
        Assert.Throws<IOException>(() => notes.ReadAll());
        Assert.Equal(broken, File.ReadAllText(resolutionsPath));
        Assert.Equal(broken, File.ReadAllText(notesPath));
    }

    [Fact]
    public void LocalIncidentCommentSurvivesSqlRecoveryAndProcessRestart()
    {
        var directory = Path.Combine(tempDir, "fallback");
        var fallback = new IncidentNotesStore(directory).Save(1, "investigating", "Operator", "Saved offline");
        var recovered = new Dictionary<long, IncidentNote>
        {
            [1] = fallback with { Comment = "Old SQL version", UpdatedAtUtc = fallback.UpdatedAtUtc.AddMinutes(-1) },
            [2] = fallback with { IncidentId = 2 }
        };
        var local = new IncidentNotesStore(directory).ReadAll();
        Assert.Equal("Saved offline", IncidentNotesStore.Merge(recovered, local)[1].Comment);
        Assert.Equal(recovered[2], IncidentNotesStore.Merge(recovered, local)[2]);
        recovered[1] = recovered[1] with { UpdatedAtUtc = fallback.UpdatedAtUtc.AddMinutes(1) };
        Assert.Equal(recovered[1], IncidentNotesStore.Merge(recovered, local)[1]);
    }

    [Fact]
    public void AuditFinalizationFailureDoesNotReportCommittedActionAsFailed()
    {
        var directory = Path.Combine(tempDir, "audit");
        var folder = Path.Combine(directory, "activity", "incident", "1");
        var audit = new OperatorAudit(directory, Microsoft.Extensions.Logging.Abstractions.NullLogger<OperatorAudit>.Instance);
        var result = audit.Record("incident", "1", "investigating", AccessRole.Operator, () =>
        {
            var pending = Assert.Single(Directory.GetFiles(folder, "*.pending"));
            Directory.CreateDirectory(Path.ChangeExtension(pending, ".json"));
            return "committed";
        });
        Assert.Equal("committed", result);
        Assert.Single(Directory.GetFiles(folder, "*.pending"));
    }

    [Fact]
    public void PreviousMonthIntakeStillAffectsHealth()
    {
        var timestamp = new DateTime(2026, 12, 31, 23, 58, 0);
        var channel = new ChannelMetrics("217_TEST", true, false, false, "incoming", "catalog", true, 1, 1, 1, 0, 1, timestamp,
            LastCompletedAt: timestamp.AddMinutes(5))
        {
            ActiveIntakeErrorRefs = [new("123", true, false, timestamp)]
        };
        var projected = Journal.Project(channel, new Dictionary<string, ResolvedErrorRecord>());
        Assert.Equal(ChannelHealth.Error, projected.HealthStatus);
        Assert.Equal(0, projected.MonthIntakeErrors);
        Assert.Equal(1, projected.UnresolvedIntakeErrors);
        Assert.Equal(timestamp, projected.FirstOpenErrorAt);
    }

    [Fact]
    public async Task InternalErrorsAreSanitized()
    {
        var response = await client!.GetAsync("/api/fault-test");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.DoesNotContain("internal-test-marker", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CannotReadBodyByDefault()
    {
        var result = await client!.GetAsync("/api/packages/body?channel=test&deliveryId=1");
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
    }

    [Fact]
    public async Task CancellationWhileWaitingForAnalyticsSlot()
    {
        var gate = new AnalyticsCache(1);
        var completion = new TaskCompletionSource<int>();
        var first = gate.GetOrCreateAsync("busy", TimeSpan.FromMinutes(1), () => completion.Task);
        using var cts = new CancellationTokenSource();
        var second = gate.GetOrCreateAsync("other", TimeSpan.FromMinutes(1), () => Task.FromResult(1), token: cts.Token);
        cts.Cancel();
        try { await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(1))); }
        finally { completion.SetResult(1); await first; }
    }

    [Theory]
    [InlineData("2028-02",29)]
    [InlineData("2026-12",31)]
    public void CalendarUsesExclusiveEnd(string value,int length)
    {
        Assert.True(EndpointHelpers.TryParseMonth(value,out var start,out var end));
        Assert.Equal(start!.Value.AddDays(length),end);
        Assert.False(EndpointHelpers.TryParseMonth("9999-12",out _,out _));
    }
    [Fact]
    public void PeriodRejectsMixedOrReversedRanges()
    {
        Assert.False(JournalPeriod.TryCreate("2027-01",1,null,null,out _));
        Assert.False(JournalPeriod.TryCreate(null,null,"2027-01-03","2027-01-01",out _));
        Assert.True(JournalPeriod.TryCreate(null,null,"2026-12-31","2027-01-01",out var period));
        Assert.Equal(new DateTime(2027,1,2), period.End);
        Assert.True(JournalPeriod.TryCreate(null,1,null,null,out var rolling));
        var now = new DateTime(2027,1,1,3,10,0);
        Assert.Equal(now.AddTicks(1),rolling.EndAt(now));
        Assert.Equal(period.End,period.EndAt(now));
        Assert.Equal(new DateTime(2026,12,31,3,10,0),rolling.StartAt(new DateTime(2027,1,1,3,10,0)));
    }

    [Fact]
    public async Task Healthz_And_Metrics_ReturnObservabilityPayload_WithSecurityHeaders()
    {
        var healthResp = await client!.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
        Assert.Equal("nosniff", healthResp.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", healthResp.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", healthResp.Headers.GetValues("Content-Security-Policy").Single());

        using var healthDoc = JsonDocument.Parse(await healthResp.Content.ReadAsStringAsync());
        Assert.True(healthDoc.RootElement.TryGetProperty("version", out var ver) && !string.IsNullOrWhiteSpace(ver.GetString()));
        Assert.True(healthDoc.RootElement.GetProperty("storageHealthy").GetBoolean());

        var metricsResp = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResp.StatusCode);
        Assert.Equal("text/plain", metricsResp.Content.Headers.ContentType?.MediaType);
        var metricsText = await metricsResp.Content.ReadAsStringAsync();
        Assert.Contains("amsresolver_build_info{", metricsText);
        Assert.Contains("amsresolver_channels_total ", metricsText);
        Assert.Contains("amsresolver_open_package_errors_total ", metricsText);
        Assert.Contains("amsresolver_audit_pending_files ", metricsText);
    }

    [Fact]
    public async Task SlaEndpoint_ReturnsCalculatedReliabilityMetrics()
    {
        var monitor = app!.Services.GetRequiredService<MonitorState>();
        var now = DateTimeOffset.UtcNow;
        monitor.Succeeded(new(
            now,
            5,
            [
                new ChannelMetrics("217_WORKORDER-TOIR-GDP", true, false, false, "outgoing", "catalog", true,
                    10, 10, 10, 0, 0, now.DateTime, LastCompletedAt: now.DateTime, HealthStatus: ChannelHealth.Ok, HealthLabel: "В норме"),
                new ChannelMetrics("219_TMCUSED_TOIR_GDP", true, false, false, "outgoing", "catalog", true,
                    10, 8, 8, 2, 0, now.DateTime, UnresolvedPackageErrors: 2, LastCompletedAt: now.DateTime, HealthStatus: ChannelHealth.Error, HealthLabel: "Ошибка обработки")
                {
                    ActivePackageErrorRefs = [new("1001", true, true, now.DateTime), new("1002", true, true, now.DateTime)]
                }
            ],
            0,
            now));

        var slaResp = await client!.GetAsync("/api/analytics/sla?days=30");
        Assert.Equal(HttpStatusCode.OK, slaResp.StatusCode);
        using var slaDoc = JsonDocument.Parse(await slaResp.Content.ReadAsStringAsync());
        Assert.Equal(30, slaDoc.RootElement.GetProperty("days").GetInt32());
        Assert.Equal(2, slaDoc.RootElement.GetProperty("activeChannelsCount").GetInt32());
        Assert.Equal(1, slaDoc.RootElement.GetProperty("healthyChannelsCount").GetInt32());
        Assert.Equal(50.0, slaDoc.RootElement.GetProperty("channelHealthPercent").GetDouble());
        Assert.Single(slaDoc.RootElement.GetProperty("topProblemChannels").EnumerateArray());
    }

    [Fact]
    public void OperatorAudit_ReconcilesLeftoverPendingFilesOnStartup()
    {
        var directory = Path.Combine(tempDir, "audit-recovery");
        var folder = Path.Combine(directory, "activity", "incident", "42");
        Directory.CreateDirectory(folder);
        var leftover = new OperatorEvent(DateTimeOffset.UtcNow, "operator", "investigating", "42", "ivanov.m");
        var pendingPath = Path.Combine(folder, $"{leftover.At.UtcTicks:D19}-{Guid.NewGuid():N}.pending");
        File.WriteAllText(pendingPath, JsonSerializer.Serialize(leftover));

        var audit = new OperatorAudit(directory, Microsoft.Extensions.Logging.Abstractions.NullLogger<OperatorAudit>.Instance);
        Assert.Equal(0, audit.PendingCount());
        var events = audit.Read(42);
        var recovered = Assert.Single(events);
        Assert.Equal("investigating", recovered.Action);
        Assert.Equal("ivanov.m", recovered.Actor);
    }

    [Fact]
    public void AccessGuard_ResolveActor_HonorsTrustedLocalProxyAndRejectsUntrusted()
    {
        var trustedGuard = new AccessGuard(new AccessControlOptions
        {
            AllowLocalWithoutKey = true,
            TrustLocalProxyIdentity = true
        }, editProfilesEnabled: false);

        var localCtx = new DefaultHttpContext();
        localCtx.Connection.RemoteIpAddress = IPAddress.Loopback;
        localCtx.Connection.LocalIpAddress = IPAddress.Loopback;
        localCtx.Request.Host = new HostString("127.0.0.1", 8799);
        localCtx.Request.Headers["X-Forwarded-User"] = "DOMAIN\\operator1";
        Assert.Equal("DOMAIN\\operator1", trustedGuard.ResolveActor(localCtx));

        var rebindCtx = new DefaultHttpContext();
        rebindCtx.Connection.RemoteIpAddress = IPAddress.Loopback;
        rebindCtx.Request.Host = new HostString("evil.example");
        rebindCtx.Request.Headers["X-Forwarded-User"] = "spoofed-rebind";
        Assert.Equal("viewer", trustedGuard.ResolveActor(rebindCtx));

        var remoteCtx = new DefaultHttpContext();
        remoteCtx.Connection.RemoteIpAddress = IPAddress.Parse("10.20.30.40");
        remoteCtx.Connection.LocalIpAddress = IPAddress.Parse("10.20.30.1");
        remoteCtx.Request.Host = new HostString("127.0.0.1", 8799);
        remoteCtx.Request.Headers["X-Forwarded-User"] = "spoofed-admin";
        Assert.Equal("viewer", trustedGuard.ResolveActor(remoteCtx));
    }

    [Fact]
    public async Task CoverageSettingsEndpoints_SupportCrudPreviewAndOptimisticConcurrency()
    {
        var getResp = await client!.GetAsync("/api/coverage-settings");
        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
        using var getDoc = JsonDocument.Parse(await getResp.Content.ReadAsStringAsync());
        var revision = getDoc.RootElement.GetProperty("revision").GetString()!;
        Assert.True(getDoc.RootElement.GetProperty("editable").GetBoolean());

        var newCard = new
        {
            key = "218",
            code = "218",
            title = "218 · Заявки на ТМЦ",
            channelId = "218_ORDERFORM-TOIR-GDP",
            webSchema = "web",
            webTable = "218_ORDERFORM-TOIR-GDP",
            viewSchema = "web",
            viewName = "v218_ORDERFORM-TOIR-GDP",
            mode = "view",
            keyColumn = "itemID"
        };

        var forbidden = await client.PutAsJsonAsync("/api/coverage-settings", new { cards = new[] { newCard }, revision });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var previewReq = new HttpRequestMessage(HttpMethod.Post, "/api/coverage-settings/preview")
        {
            Content = JsonContent.Create(new { card = newCard })
        };
        previewReq.Headers.Add(AccessGuard.EditHeader, "1");
        var previewResp = await client.SendAsync(previewReq);
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        using var previewDoc = JsonDocument.Parse(await previewResp.Content.ReadAsStringAsync());
        Assert.True(previewDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(previewDoc.RootElement.GetProperty("sqlSkipped").GetBoolean());

        using var saveReq = new HttpRequestMessage(HttpMethod.Put, "/api/coverage-settings")
        {
            Content = JsonContent.Create(new { cards = new[] { newCard }, revision })
        };
        saveReq.Headers.Add(AccessGuard.EditHeader, "1");
        var saveResp = await client.SendAsync(saveReq);
        Assert.Equal(HttpStatusCode.OK, saveResp.StatusCode);

        using var conflictReq = new HttpRequestMessage(HttpMethod.Put, "/api/coverage-settings")
        {
            Content = JsonContent.Create(new { cards = Array.Empty<object>(), revision })
        };
        conflictReq.Headers.Add(AccessGuard.EditHeader, "1");
        var conflictResp = await client.SendAsync(conflictReq);
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
    }
}
