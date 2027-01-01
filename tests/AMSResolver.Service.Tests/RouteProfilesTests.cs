using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class RouteProfilesTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "amsr-routes-tests-" + Guid.NewGuid().ToString("N"));

    public RouteProfilesTests()
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "test.sql"), "SELECT 1 FROM {{rowsTable}} WHERE {{orderKey}} = @wono");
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
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void BuildPreviewProfile_ExpandsSqlTemplate()
    {
        var profiles = new RouteProfiles(tempDir);
        var settings = profiles.ReadSettings();

        var compiled = profiles.BuildPreviewProfile(settings.Profiles[0]);
        Assert.Equal("217", compiled.Code);
        Assert.Contains("[web].[T217]", compiled.Sql);
        Assert.Contains("[wono]", compiled.Sql);
    }

    [Fact]
    public void BuildPreviewProfile_RejectsInvalidSqlIdentifier()
    {
        var profiles = new RouteProfiles(tempDir);
        var bad = profiles.ReadSettings().Profiles[0] with { RowsTable = "T217; DROP TABLE x" };

        Assert.Throws<InvalidDataException>(() => profiles.BuildPreviewProfile(bad));
    }

    [Fact]
    public void Save_RejectsStaleRevision()
    {
        var profiles = new RouteProfiles(tempDir);
        var entry = profiles.ReadSettings().Profiles[0] with { Name = "Updated" };

        Assert.False(profiles.Save(entry, create: false, revision: "stale-rev"));
    }

    [Fact]
    public void SaveAndRollback_CreatesAuditHistoryAndRestoresPreviousVersion()
    {
        var profiles = new RouteProfiles(tempDir);
        var (initial, rev) = profiles.ReadSettings();
        var updated = initial[0] with { Name = "Наряды (изм.)" };

        Assert.True(profiles.Save(updated, create: false, revision: rev, author: "TestUser"));
        Assert.Equal("Наряды (изм.)", profiles.ReadSettings().Profiles[0].Name);

        var history = profiles.ReadHistory();
        Assert.Single(history);
        Assert.Equal("TestUser", history[0].Author);
        Assert.Equal("update", history[0].Action);

        Assert.True(profiles.Rollback(history[0].VersionId, "RollbackUser"));
        Assert.Equal("Наряды", profiles.ReadSettings().Profiles[0].Name);
        Assert.Equal(2, profiles.ReadHistory().Count);
    }
}
