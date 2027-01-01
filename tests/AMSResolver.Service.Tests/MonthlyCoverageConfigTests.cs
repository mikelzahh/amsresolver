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
}
