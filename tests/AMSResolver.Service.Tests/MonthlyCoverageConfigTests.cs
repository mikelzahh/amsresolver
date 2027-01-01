using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class MonthlyCoverageConfigTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "amsr-cov-tests-" + Guid.NewGuid().ToString("N"));

    public MonthlyCoverageConfigTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void LoadSpecs_FallsBackToDefaults_WhenFileMissing()
    {
        var coverage = new SqlMonthlyCoverage("Server=localhost;Database=none;", tempDir);
        var specs = coverage.LoadSpecs();

        Assert.Equal(SqlMonthlyCoverage.DefaultSpecs.Length, specs.Count);
        Assert.Contains(specs, s => s.Key == "217");
        Assert.Contains(specs, s => s.Key == "502:altan");
    }

    [Fact]
    public void LoadSpecs_LoadsValidCustomCards_AndSkipsInvalidIdentifiers()
    {
        File.WriteAllText(Path.Combine(tempDir, "monthly-coverage.json"), """
            [
              {
                "key": "custom-217",
                "code": "217",
                "title": "217 · Пользовательская",
                "channelId": "217_WORKORDER-TOIR-GDP",
                "webSchema": "web",
                "webTable": "217_WORKORDER-TOIR-GDP",
                "viewSchema": "web",
                "viewName": null,
                "mode": "workOrder"
              },
              {
                "key": "evil",
                "code": "999",
                "title": "SQL Injection Attempt",
                "channelId": "999_EVIL",
                "webSchema": "web",
                "webTable": "T; DROP TABLE x;--",
                "viewSchema": "web",
                "viewName": null,
                "mode": "workOrder"
              }
            ]
            """);

        var coverage = new SqlMonthlyCoverage("Server=localhost;Database=none;", tempDir);
        var specs = coverage.LoadSpecs();

        Assert.Single(specs);
        Assert.Equal("custom-217", specs[0].Key);
    }

    [Fact]
    public void LoadSpecs_HonorsExplicitEmptyArray_AndSupportsGenericChannelPair()
    {
        File.WriteAllText(Path.Combine(tempDir, "monthly-coverage.json"), "[]");
        var emptyCoverage = new SqlMonthlyCoverage("Server=localhost;Database=none;", tempDir);
        Assert.Empty(emptyCoverage.LoadSpecs());

        File.WriteAllText(Path.Combine(tempDir, "monthly-coverage.json"), """
            [
              {
                "key": "402:mes",
                "code": "402",
                "title": "402 → 403 · Наряды MES",
                "channelId": "402_WORKORDER_TOIR_MES",
                "webSchema": "web",
                "webTable": "403_REPORT_MES_TOIR",
                "viewSchema": "web",
                "viewName": null,
                "mode": "channelPair",
                "sourceSchema": "web",
                "sourceTable": "402_WORKORDER_TOIR_MES"
              }
            ]
            """);
        var pairSpecs = emptyCoverage.LoadSpecs();
        var pair = Assert.Single(pairSpecs);
        Assert.Equal("channelPair", pair.Mode);
        Assert.Equal("402_WORKORDER_TOIR_MES", pair.SourceTable);
    }
}
