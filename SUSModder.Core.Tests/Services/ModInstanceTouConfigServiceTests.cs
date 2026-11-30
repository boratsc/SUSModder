using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

// ToU podmienia static SettingsPathOverride procesu, więc dzieli kolekcję naprawy zestawów (DisableParallelization):
// jest uruchamiany sam, więc inne klasy nie zobaczą podmienionej ścieżki, a on nie zobaczy cudzej.
[Collection("Mod pack installation")]
public class ModInstanceTouConfigServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _globalPath;
    private readonly string? _previousSettingsPathOverride;

    public ModInstanceTouConfigServiceTests()
    {
        // Ścieżka globalnego configu jest wstrzykiwana instancyjnie na unikalny sandbox tego testu:
        // żaden realny `AppData\LocalLow` ani zmienna procesu nie bierze udziału.
        _tempDir = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        _globalPath = Path.Combine(_tempDir, "LocalLow", "Innersloth", "Among Us", ModInstanceTouConfigService.DefaultConfigName);
        AssertSandboxed(_globalPath);
        _previousSettingsPathOverride = ModInstanceTouConfigService.SettingsPathOverride;
        ModInstanceTouConfigService.SettingsPathOverride = _globalPath;
    }

    [Fact]
    public void SaveSnapshot_AndApply_RoundTripsJson()
    {
        using var db = CreateDb();
        var repo = new ModInstanceRepository(db);
        repo.AddInstance(new ModInstance
        {
            InstanceId = "tou-test",
            DisplayName = "ToU test",
            BaseModId = 10,
            BaseModName = "Town of Us",
            InstallPath = Path.Combine(_tempDir, "tou"),
            Platform = "steam"
        });

        const string json = "{\"test\":true}";
        ModInstanceTouConfigService.SaveSnapshot(repo, "tou-test", json);
        AssertSandboxed(ModInstanceTouConfigService.GetGlobalTouSettingsPath());

        var applied = ModInstanceTouConfigService.TryApplyInstanceConfigToGlobal(repo, "tou-test");
        Assert.True(applied);
        Assert.True(ModInstanceTouConfigService.TryReadGlobalFile(out var read));
        Assert.Equal(json, read);
    }

    [Fact]
    public void ApplyJsonToGlobalFile_CreatesMissingTargetDirectory()
    {
        using var db = CreateDb();
        AssertSandboxed(ModInstanceTouConfigService.GetGlobalTouSettingsPath());
        Assert.False(Directory.Exists(Path.GetDirectoryName(_globalPath)!));

        ModInstanceTouConfigService.ApplyJsonToGlobalFile("{\"roles\":0}");

        Assert.Equal("{\"roles\":0}", File.ReadAllText(_globalPath));
    }

    private DatabaseService CreateDb()
    {
        var db = new DatabaseService(Path.Combine(_tempDir, Guid.NewGuid().ToString("N"), "susmodder.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        return db;
    }

    [Fact]
    public void SaveSnapshot_ReplacesPreviousInOneTransaction()
    {
        using var db = CreateDb();
        var inner = new ModInstanceRepository(db);
        inner.AddInstance(new ModInstance { InstanceId = "tou-test", DisplayName = "ToU test", Platform = "steam" });
        inner.AddConfig(new ModInstanceConfig
        {
            InstanceId = "tou-test", ConfigType = "tou", ConfigName = "saved", ConfigJson = "{\"roles\":1}"
        });
        var repo = new CountingRepository(inner);

        ModInstanceTouConfigService.SaveSnapshot(repo, "tou-test", "{\"roles\":2}");

        Assert.Equal(1, repo.TransactionCalls);
        var snapshot = Assert.Single(inner.GetConfigs("tou-test"));
        Assert.Equal("{\"roles\":2}", snapshot.ConfigJson);
    }

    [Fact]
    public void SaveSnapshot_FailsInsideTransaction_PreviousSnapshotIsNotDeleted()
    {
        using var db = CreateDb();
        var inner = new ModInstanceRepository(db);
        inner.AddInstance(new ModInstance { InstanceId = "tou-test", DisplayName = "ToU test", Platform = "steam" });
        inner.AddConfig(new ModInstanceConfig
        {
            InstanceId = "tou-test", ConfigType = "tou", ConfigName = "saved", ConfigJson = "{\"roles\":1}"
        });
        var repo = new FailingTransactionRepository(inner) { FailConfigWritesFromCall = 1 };

        Assert.Throws<InvalidOperationException>(
            () => ModInstanceTouConfigService.SaveSnapshot(repo, "tou-test", "{\"roles\":2}"));

        // Transakcja wycofana: poprzedni snapshot zostaje nietknięty (nie ginie, nie dubluje).
        var snapshot = Assert.Single(inner.GetConfigs("tou-test"));
        Assert.Equal("saved", snapshot.ConfigName);
        Assert.Equal("{\"roles\":1}", snapshot.ConfigJson);
    }

    [Fact]
    public void TryReadGlobalFile_ReadsExplicitlySeededFile()
    {
        var path = ModInstanceTouConfigService.GetGlobalTouSettingsPath();
        AssertSandboxed(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"roles\":2}");

        Assert.True(ModInstanceTouConfigService.TryReadGlobalFile(out var read));
        Assert.Equal("{\"roles\":2}", read);
    }

    [Fact]
    public void ApplyJsonToGlobalFile_ReplacesWholeFileWithoutPartialContent()
    {
        var path = ModInstanceTouConfigService.GetGlobalTouSettingsPath();
        AssertSandboxed(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, new string('x', 100_000));

        ModInstanceTouConfigService.ApplyJsonToGlobalFile("{\"roles\":3}");

        Assert.Equal("{\"roles\":3}", File.ReadAllText(path));
    }

    [Fact]
    public async Task ConcurrentWriters_FinalFileIsOneCompleteWrite()
    {
        var path = ModInstanceTouConfigService.GetGlobalTouSettingsPath();
        AssertSandboxed(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var first = "{\"roles\":1," + new string('a', 50_000) + "}";
        var second = "{\"roles\":2," + new string('b', 50_000) + "}";
        var token = TestContext.Current.CancellationToken;
        var firstWriter = Task.Run(() =>
        {
            for (var i = 0; i < 20; i++)
                ModInstanceTouConfigService.ApplyJsonToGlobalFile(first);
        }, token);
        var secondWriter = Task.Run(() =>
        {
            for (var i = 0; i < 20; i++)
                ModInstanceTouConfigService.ApplyJsonToGlobalFile(second);
        }, token);

        await Task.WhenAll(firstWriter, secondWriter).WaitAsync(TestContext.Current.CancellationToken);
        var actual = File.ReadAllText(path);
        Assert.True(actual == first || actual == second);
    }

    [Fact]
    public void TryReadGlobalFile_MissingFile_ReturnsFalse()
    {
        AssertSandboxed(ModInstanceTouConfigService.GetGlobalTouSettingsPath());
        Assert.False(ModInstanceTouConfigService.TryReadGlobalFile(out var read));
        Assert.Null(read);
    }

    // Każdy zapis/odczyt testu musi trafić w unikalny sandbox — nigdy w realną ścieżkę profilu.
    private void AssertSandboxed(string path)
    {
        Assert.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(_tempDir)) + Path.DirectorySeparatorChar,
            Path.GetFullPath(path),
            StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CountingRepository(IModInstanceRepository inner) : IModInstanceRepository
    {
        public int TransactionCalls { get; private set; }
        public bool RunInTransaction(Func<bool> action)
        {
            TransactionCalls++;
            return inner.RunInTransaction(action);
        }
        public List<ModInstance> GetAllInstancesIncludingRepairing() => inner.GetAllInstancesIncludingRepairing();
        public List<ModInstance> GetAllInstances() => inner.GetAllInstances();
        public List<ModInstance> GetPackInstances() => inner.GetPackInstances();
        public ModInstance? GetInstance(string instanceId) => inner.GetInstance(instanceId);
        public List<ModInstance> GetInstancesForBaseMod(int baseModId) => inner.GetInstancesForBaseMod(baseModId);
        public void AddInstance(ModInstance instance) => inner.AddInstance(instance);
        public void UpdateInstance(ModInstance instance) => inner.UpdateInstance(instance);
        public void DeleteInstance(string instanceId) => inner.DeleteInstance(instanceId);
        public void RenameInstance(string instanceId, string displayName) => inner.RenameInstance(instanceId, displayName);
        public void UpdateLastLaunched(string instanceId) => inner.UpdateLastLaunched(instanceId);
        public List<ModInstanceDll> GetDlls(string instanceId) => inner.GetDlls(instanceId);
        public long AddDll(ModInstanceDll dll) => inner.AddDll(dll);
        public void RemoveDll(long id) => inner.RemoveDll(id);
        public List<ModInstanceConfig> GetConfigs(string instanceId) => inner.GetConfigs(instanceId);
        public long AddConfig(ModInstanceConfig config) => inner.AddConfig(config);
        public void UpdateConfig(ModInstanceConfig config) => inner.UpdateConfig(config);
        public void DeleteConfig(long id) => inner.DeleteConfig(id);
    }

    public void Dispose()
    {
        ModInstanceTouConfigService.SettingsPathOverride = _previousSettingsPathOverride;
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // best-effort
        }
    }
}