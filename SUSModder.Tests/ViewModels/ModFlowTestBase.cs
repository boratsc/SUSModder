using System.Net;
using System.Text;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Tests.Headless;
using SUSModder.ViewModels;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Wspólna baza testów przepływów instalacji i aktualizacji moda (SUS-72). Prawdziwe zostają: MainWindowViewModel,
/// OperationRunner, ModInstallTransaction, wycofanie konfiguracji, panele po instalacji i toasty. Podmieniony jest tylko
/// ModManager.ModifyAsync (<see cref="MainWindowViewModel.ModifyOverride"/>), czyli pobieranie i rozpakowanie archiwum.
/// Tryb platformy ("steam") ustawiamy w bazie ustawień przed startem VM; null zostawia go pustym (nieznana platforma).
/// </summary>
public abstract class ModFlowTestBase : MainWindowHeadlessTestBase
{
    protected const string ModName = "TestMod";
    protected const int ModId = 1;

    internal FakeInstaller Installer { get; } = new();
    internal StatefulModRepository Repo { get; private set; } = null!;

    protected static ModConfiguration FullMod(string version = "1.0.0", string? installPath = null, string name = ModName, int id = ModId) =>
        new() { Id = id, ModName = name, ModType = "full", ModVersion = version, InstallPath = installPath };

    /// <summary>VM z podanym katalogiem, stanowym repozytorium konfiguracji i fałszywym instalatorem.</summary>
    protected async Task<MainWindowViewModel> OpenAsync(string? mode, params ModConfiguration[] catalog)
    {
        await Db.InitializeAsync();
        if (mode != null)
            new UserSettingsService(new UserSettingsRepository(Db)).UpdateUserSetting(s => s.Mode = mode);

        var vm = await CreateViewModelAsync(catalog);
        // Baza w pamięci z szwu rzuca przy zapisie, a przepływy zapisują konfigurację (UpdateMods, SaveConfig).
        Repo = new StatefulModRepository(catalog.Select(m => m.Copy()));
        ConfigManager.SetRepository(Repo);
        vm.ModifyOverride = Installer.RunAsync;
        return vm;
    }

    /// <summary>Katalog zainstalowanego moda z mapą instalacji i plikiem "old.txt" (znacznik starej zawartości).</summary>
    protected async Task<string> InstallOnDiskAsync(string version = "1.0.0", string name = ModName, int id = ModId, bool withMap = true)
    {
        var dir = Path.Combine(ModsRoot, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "old.txt"), "old");
        if (withMap)
            await FullModArchive.SaveInstallationMapV1Async(FullMod(version, dir, name, id), "steam", dir, "test", _ => { });
        return dir;
    }

    /// <summary>Katalog API zwracany przy sprawdzaniu aktualizacji (host fałszywy, bez sieci).</summary>
    protected void ScriptCatalog(string version, string name = ModName, int id = ModId)
    {
        var body = $"{{\"data\":[{{\"id\":{id},\"name\":\"{name}\",\"type\":\"full\",\"currentVersion\":\"{version}\"}}],\"meta\":{{\"total\":1}}}}";
        Http.Script("/api/v2/catalog", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
    }

    protected static async Task WaitUntilAsync(Func<bool> condition, string what, int attempts = 1500)
    {
        for (var i = 0; i < attempts && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), $"Warunek nie został spełniony w limicie czasu: {what}.");
    }

    /// <summary>Czeka na dialog inline, zapisuje jego treść i zamyka go (domyślnie "tak").</summary>
    protected static async Task<(string Title, string Message)> TakeDialogAsync(MainWindowViewModel vm, bool accept = true)
    {
        await WaitUntilAsync(() => vm.IsInlineDialogVisible, "dialog inline");
        var dialog = (vm.InlineDialogTitle, vm.InlineDialogMessage);
        vm.ResolveInlineDialog(accept);
        Dispatcher.UIThread.RunJobs();
        return dialog;
    }

    protected static async Task FinishAsync(Task run, string what = "koniec operacji")
    {
        await WaitUntilAsync(() => run.IsCompleted, what);
        await run;
    }

    protected static async Task<T> FinishAsync<T>(Task<T> run, string what = "koniec operacji")
    {
        await WaitUntilAsync(() => run.IsCompleted, what);
        return await run;
    }

    protected static ModItem CardOf(MainWindowViewModel vm, string name = ModName) => vm.Mods.Single(m => m.Name == name);

    protected static IEnumerable<ToastNotification> ToastsStartingWith(MainWindowViewModel vm, string prefix) =>
        vm.ToastService.ActiveToasts.Where(t => t.Title.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    protected static string[] SiblingsOf(string dir, string marker) =>
        Directory.GetDirectories(Path.GetDirectoryName(dir)!, Path.GetFileName(dir) + marker + "*");

    protected static async Task<FullModInstallation?> ReadMapAsync(string dir) =>
        (await InstallationMapManager.LoadInstallationMapAsync(dir))?.FullMod;
}

/// <summary>Jedno wywołanie fałszywego instalatora.</summary>
internal sealed record InstallCall(
    string ModName, string? Version, string? InstallPath, bool IsBeta, string? PreparedTarget);

/// <summary>
/// Zastępuje ModManager.ModifyAsync. Domyślnie "instaluje" jak prawdziwy: tworzy katalog z plikiem, zapisuje mapę instalacji
/// i stan instalacji w konfiguracji (ModManager.InstallStateRow). Zachowanie można podmienić (porażka, wyjątek, bramka).
/// </summary>
internal sealed class FakeInstaller
{
    private readonly List<InstallCall> _calls = new();

    public IReadOnlyList<InstallCall> Calls { get { lock (_calls) return _calls.ToList(); } }

    /// <summary>Podmiana zachowania; null = udana instalacja.</summary>
    public Func<ModConfiguration, List<ModConfiguration>, string?, Task<ModInstallResult>>? Behavior { get; set; }

    public void FailWith(string message, string? code = null, Action<string>? partialWrite = null) =>
        Behavior = (cfg, _, prepared) =>
        {
            if (partialWrite != null && prepared != null)
                partialWrite(prepared);
            return Task.FromResult(ModInstallResult.Failed(message, null, code));
        };

    public async Task<ModInstallResult> RunAsync(
        ModConfiguration cfg, List<ModConfiguration> all, string? prepared, IDiagnosticsOutput log)
    {
        lock (_calls)
            _calls.Add(new InstallCall(cfg.ModName, cfg.ModVersion, cfg.InstallPath, cfg.IsBeta, prepared));
        log.Write($"[FakeInstaller] {cfg.ModName} {cfg.ModVersion}");
        if (Behavior != null)
            return await Behavior(cfg, all, prepared);
        return await SucceedAsync(cfg, all, prepared);
    }

    public static async Task<ModInstallResult> SucceedAsync(ModConfiguration cfg, List<ModConfiguration> all, string? prepared)
    {
        var dir = prepared ?? ModManager.ResolveDefaultInstallDirectory(cfg.ModName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mod.dll"), "v" + cfg.ModVersion);

        var existing = all.FirstOrDefault(c => c.Id == cfg.Id);
        if (existing != null) existing.InstallPath = dir;
        ConfigManager.UpdateMods(rows => ModManager.InstallStateRow(rows, cfg, dir, DateTime.Now));
        await FullModArchive.SaveInstallationMapV1Async(cfg, "steam", dir, "test", _ => { });
        return ModInstallResult.Succeeded();
    }
}

/// <summary>Repozytorium konfiguracji z prawdziwym stanem (upsert po Id) i migawkami zapisów; zwraca kopie jak baza.</summary>
internal sealed class StatefulModRepository : IModRepository
{
    private readonly List<ModConfiguration> _rows;
    private readonly object _gate = new();

    public StatefulModRepository(IEnumerable<ModConfiguration> rows) => _rows = rows.ToList();

    public int SaveCount { get; private set; }

    public ModConfiguration Row(int id = 1) { lock (_gate) return _rows.Single(r => r.Id == id).Copy(); }

    public void Remove(int id) { lock (_gate) _rows.RemoveAll(r => r.Id == id); }

    public List<ModConfiguration> GetAllMods() { lock (_gate) return _rows.Select(r => r.Copy()).ToList(); }

    public void SaveAllMods(List<ModConfiguration> mods)
    {
        lock (_gate)
        {
            SaveCount++;
            foreach (var mod in mods)
            {
                var copy = mod.Copy();
                var i = _rows.FindIndex(r => r.Id == copy.Id);
                if (i >= 0) _rows[i] = copy; else _rows.Add(copy);
            }
        }
    }

    public void UpdateMod(ModConfiguration mod) => SaveAllMods(new List<ModConfiguration> { mod });
    public void DeleteMod(int id) => Remove(id);
    public void ClearCache() { }
    public Task<bool> RefreshFromApiAsync() => Task.FromResult(false);
    public Task<bool> ApplyRemoteCatalogAsync(List<ModConfiguration> apiMods) => Task.FromResult(false);
    public bool UpdatePopularity(IReadOnlyDictionary<int, int> popularityById) => false;
    public void SaveModVirusTotalData(int modId, string? scanStatus, string? permalink, string? lastCheckedAt,
        string? stats, string? aiReviewStatus, string? aiReviewSummary) { }
}
