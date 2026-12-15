using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Repositories;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-49, review #107: sprawdzenie aktualizacji rozróżnia brak katalogu i nie nadpisuje cudzych wierszy.</summary>
[Collection("Mod pack installation")] // ConfigManager jest statyczny
public sealed class ModUpdateManagerCatalogTests : IDisposable
{
    private sealed class Catalog(List<ModConfiguration>? mods) : ConfigRepository(Path.GetTempPath())
    {
        public override Task<List<ModConfiguration>?> LoadConfigFromApiAsync(IDiagnosticsOutput? log = null) =>
            Task.FromResult(mods?.ConvertAll(m => m.Copy()));
    }

    /// <summary>Baza w pamięci; <see cref="FirstRead"/> podmienia pierwszy odczyt (migawka sprzed cofnięcia).</summary>
    private sealed class Store : IModRepository
    {
        public Dictionary<int, ModConfiguration> Rows { get; } = new();
        public List<ModConfiguration>? FirstRead { get; set; }
        public List<int> Saved { get; } = new();

        public List<ModConfiguration> GetAllMods()
        {
            var first = FirstRead;
            FirstRead = null;
            return (first ?? Rows.Values.ToList()).ConvertAll(m => m.Copy());
        }

        public void SaveAllMods(List<ModConfiguration> mods)
        {
            foreach (var mod in mods)
            {
                Saved.Add(mod.Id);
                Rows[mod.Id] = mod.Copy();
            }
        }

        public Task<bool> ApplyRemoteCatalogAsync(List<ModConfiguration> apiMods) => Task.FromResult(false);
        public bool UpdatePopularity(IReadOnlyDictionary<int, int> popularityById) => false;
        public void UpdateMod(ModConfiguration mod) => Rows[mod.Id] = mod.Copy();
        public void DeleteMod(int id) => Rows.Remove(id);
        public void ClearCache() { }
        public Task<bool> RefreshFromApiAsync() => Task.FromResult(false);
        public void SaveModVirusTotalData(int modId, string? scanStatus, string? permalink, string? lastCheckedAt, string? stats, string? aiReviewStatus, string? aiReviewSummary) { }
    }

    private static ModConfiguration Installed(int id, string name, string version, string? png) => new()
    {
        Id = id, ModName = name, ModType = "full", ModVersion = version, PngFileName = png,
        InstallPath = Path.Combine(Path.GetTempPath(), "sus49-missing", Guid.NewGuid().ToString("N"))
    };

    public void Dispose() => ConfigManager.SetRepository(new Store());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnavailableCatalogIsReportedSeparatelyFromNoUpdates(bool emptyInsteadOfNull)
    {
        var store = new Store();
        store.Rows[1] = Installed(1, "A", "1.0", "a.png");
        ConfigManager.SetRepository(store);

        var result = await new ModUpdateManager(new ConfigService(), new Catalog(emptyInsteadOfNull ? new() : null))
            .CheckForUpdatesAsync();

        Assert.True(result.Success); // dotychczasowi wołający dalej widzą „brak aktualizacji"
        Assert.True(result.CatalogUnavailable);
        Assert.Empty(result.InstalledModUpdates);
    }

    [Fact]
    public async Task LoadedCatalogWithoutUpdatesIsNotReportedAsUnavailable()
    {
        var store = new Store();
        store.Rows[1] = Installed(1, "A", "1.0", "a.png");
        ConfigManager.SetRepository(store);

        var result = await new ModUpdateManager(new ConfigService(), new Catalog([Installed(1, "A", "1.0", "a.png")]))
            .CheckForUpdatesAsync();

        Assert.True(result.Success);
        Assert.False(result.CatalogUnavailable);
    }

    // Migawka z początku sprawdzenia ma A z wersją nieudanej aktualizacji; w tym czasie FailAsync cofnął A do 1.0.
    // Uzupełnienie ikony B nie może zapisać migawki A z powrotem.
    [Fact]
    public async Task FillingMissingIconWritesOnlyThatRowOnCurrentData()
    {
        var store = new Store();
        store.Rows[1] = Installed(1, "A", "1.0", "a.png");
        store.Rows[2] = Installed(2, "B", "1.0", null);
        store.FirstRead = [Installed(1, "A", "2.0", "a.png"), store.Rows[2].Copy()];
        ConfigManager.SetRepository(store);

        await new ModUpdateManager(new ConfigService(), new Catalog(
            [Installed(1, "A", "2.0", "a.png"), Installed(2, "B", "1.0", "b.png")])).CheckForUpdatesAsync();

        Assert.Equal(new[] { 2 }, store.Saved);
        Assert.Equal("b.png", store.Rows[2].PngFileName);
        Assert.Equal("1.0", store.Rows[1].ModVersion);
    }

    [Fact]
    public void FillMissingCatalogFieldsKeepsExistingValuesAndReturnsOnlyChangedRows()
    {
        var rows = new List<ModConfiguration>
        {
            new() { Id = 1, PngFileName = "own.png" },
            new() { Id = 2 },
            new() { Id = 3 }
        };
        var filled = new Dictionary<int, (string?, string?)> { [1] = ("cat.png", null), [2] = ("b.png", "BepInEx/plugins") };

        var changed = ModUpdateManager.FillMissingCatalogFields(rows, filled);

        Assert.Equal(new[] { 2 }, changed.Select(r => r.Id));
        Assert.Equal("own.png", rows[0].PngFileName);
        Assert.Equal("BepInEx/plugins", rows[1].DllInstallPath);
    }
}
