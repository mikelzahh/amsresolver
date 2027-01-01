using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class IncidentNotesStoreTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "amsr-notes-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void SaveAndReadAll_PersistsOperatorNote()
    {
        var store = new IncidentNotesStore(tempDir);
        var saved = store.Save(42, "investigating", "Иванов", "Разбираем заявку в 1С");

        Assert.Equal(42, saved.IncidentId);
        Assert.Equal("investigating", saved.Status);

        var reloaded = new IncidentNotesStore(tempDir);
        var all = reloaded.ReadAll();
        Assert.True(all.ContainsKey(42));
        Assert.Equal("Иванов", all[42].Author);
        Assert.Equal("Разбираем заявку в 1С", all[42].Comment);
    }

    [Fact]
    public void Save_RejectsInvalidStatusOrEmptyFields()
    {
        var store = new IncidentNotesStore(tempDir);

        Assert.Throws<InvalidDataException>(() => store.Save(0, "acknowledged", "A", "B"));
        Assert.Throws<InvalidDataException>(() => store.Save(1, "unknown_status", "A", "B"));
        Assert.Throws<InvalidDataException>(() => store.Save(1, "acknowledged", "  ", "B"));
        Assert.Throws<InvalidDataException>(() => store.Save(1, "acknowledged", "A", "  "));
    }
}
