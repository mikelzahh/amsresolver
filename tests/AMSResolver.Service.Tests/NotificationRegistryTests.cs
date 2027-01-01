using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class NotificationRegistryTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "amsr-notif-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void AddAndRemoveMaintenanceWindow_PersistsCorrectly()
    {
        var registry = new NotificationRegistry(tempDir, 30);
        var start = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(2);

        var created = registry.AddWindow("Регламент 1С", start, end);
        Assert.Contains(registry.GetAllWindows(), w => w.Id == created.Id && w.Name == "Регламент 1С");

        Assert.True(registry.IsInMaintenanceWindow(start.AddMinutes(30), out var active));
        Assert.Equal(created.Id, active?.Id);
        Assert.False(registry.IsInMaintenanceWindow(end, out _));

        Assert.True(registry.RemoveWindow(created.Id));
        Assert.DoesNotContain(registry.GetAllWindows(), w => w.Id == created.Id);
    }

    [Fact]
    public void AddWindow_RejectsInvalidDateRange()
    {
        var registry = new NotificationRegistry(tempDir, 30);
        var start = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

        Assert.Throws<InvalidDataException>(() => registry.AddWindow("Bad", start, start));
        Assert.Throws<InvalidDataException>(() => registry.AddWindow("Bad", start, start.AddMinutes(-5)));
    }

    [Fact]
    public void WasFullyInsideMaintenanceWindow_DistinguishesTransientAndPersistentIncidents()
    {
        var registry = new NotificationRegistry(tempDir, 30);
        var start = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(2);
        registry.AddWindow("Ночное окно", start, end);

        Assert.True(registry.WasFullyInsideMaintenanceWindow(
            start.AddMinutes(10).UtcDateTime,
            start.AddMinutes(40).UtcDateTime));

        Assert.False(registry.WasFullyInsideMaintenanceWindow(
            start.AddMinutes(10).UtcDateTime,
            end.AddMinutes(15).UtcDateTime));

        Assert.False(registry.WasFullyInsideMaintenanceWindow(
            start.AddMinutes(-10).UtcDateTime,
            start.AddMinutes(20).UtcDateTime));
    }

    [Fact]
    public void ShouldSuppressDuringMaintenance_SuppressesOnlyTransientAfterWindow()
    {
        var registry = new NotificationRegistry(tempDir, 30);
        var start = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(1);
        registry.AddWindow("Окно", start, end);

        var transient = new IncidentLog(1, "pilot/217", "M07",
            start.AddMinutes(5).UtcDateTime, start.AddMinutes(10).UtcDateTime,
            start.AddMinutes(25).UtcDateTime, null);
        var stillOpen = new IncidentLog(2, "pilot/219", "M07",
            start.AddMinutes(5).UtcDateTime, start.AddMinutes(10).UtcDateTime,
            null, null);

        Assert.True(TestNotificationWorker.ShouldSuppressDuringMaintenance(true, stillOpen, registry));
        Assert.True(TestNotificationWorker.ShouldSuppressDuringMaintenance(false, transient, registry));
        Assert.False(TestNotificationWorker.ShouldSuppressDuringMaintenance(false, stillOpen, registry));
    }
}
