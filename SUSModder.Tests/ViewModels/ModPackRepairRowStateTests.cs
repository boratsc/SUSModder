using System;
using System.Collections.Generic;
using System.IO;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Wiersz „Moje zestawy": stan po naprawie (nowe InstanceId, odświeżenie w trakcie) i brak cichych przycisków.
/// </summary>
// Współdzieli statyczną lokalizację ModInstanceItem (ItemLabels.Initialize), więc nie może biec
// równolegle z innymi klasami modyfikującymi ten sam stan.
[Collection("Pack repair view")]
public sealed class ModPackRepairRowStateTests
{
    private static ModInstanceItem Item(string origin = ModInstanceOrigins.SharedPack) =>
        new(new ModInstance
        {
            InstanceId = "instance-1",
            DisplayName = "Test pack",
            FullModVersion = "1.2.3",
            AmongVersion = "2026.11.20",
            Origin = origin,
            SourcePackCode = "PACK-1234"
        },
        null,
        0,
        false);

    [Fact]
    public void PausedEntryHasNoGreenInstalledDot()
    {
        var paused = Item(ModInstanceOrigins.RepairInProgress);

        Assert.True(paused.IsRepairPaused);
        Assert.False(paused.ShowStatusInstalled);
        Assert.False(paused.ShowStatusUpdate);
        Assert.False(paused.ShowLaunchPack);
    }

    [Fact]
    public void MixedDateSeparatorsForTheSameGameVersionAreNotAMismatch()
    {
        var item = new ModInstanceItem(
            new ModInstance
            {
                InstanceId = "instance-1",
                DisplayName = "Test pack",
                BaseModId = 12,
                FullModVersion = "1.2.3",
                AmongVersion = "2026.11.20",
                Origin = ModInstanceOrigins.SharedPack,
                SourcePackCode = "PACK-1234"
            },
            null,
            0,
            false,
            Catalog("2026-11-20"));

        Assert.Equal("2026.11.20", item.InstalledAmongVersion);
        // Wartość zostaje w zapisie instancji — niczego nie podmieniamy, porównanie już ją rozumie.
        Assert.Equal("2026-11-20", item.RequiredAmongVersion);
        Assert.False(item.HasGameVersionMismatch);
        Assert.Equal("2026-11-20", item.DisplayAmongVersion);
        Assert.True(item.PackCompatIsReady);
    }

    [Theory]
    [InlineData("2026.08.20", "2026.11.20")] // inny dzień (08 vs 11 miesiąc) — nowsza wersja gry to naprawdę różnica
    [InlineData("2026.11.20", "2026.11.21")]
    public void ADifferentGameVersionIsReportedAsMismatch(string installed, string required)
    {
        var item = new ModInstanceItem(
            new ModInstance
            {
                InstanceId = "instance-1",
                DisplayName = "Test pack",
                BaseModId = 12,
                FullModVersion = "1.2.3",
                AmongVersion = installed,
                Origin = ModInstanceOrigins.SharedPack,
                SourcePackCode = "PACK-1234"
            },
            null,
            0,
            false,
            Catalog(required));

        Assert.True(item.HasGameVersionMismatch);
        Assert.True(item.ShowInstalledGameVersionDetails);
        Assert.True(item.ShowRequiredGameVersionDetails);
        // Nie pokazujemy jednej wersji gry jako zgodnej, gdy się różni — szczegóły biorą się z mismatch.
        Assert.Null(item.DisplayAmongVersion);
    }

    [Theory]
    [InlineData("2026.11.20")]
    [InlineData("2026-11-20")]
    public void SameGameVersionInEitherNotationIsNotAMismatch(string installed)
    {
        var item = new ModInstanceItem(
            new ModInstance
            {
                InstanceId = "instance-1",
                DisplayName = "Test pack",
                BaseModId = 12,
                FullModVersion = "1.2.3",
                AmongVersion = installed,
                Origin = ModInstanceOrigins.SharedPack,
                SourcePackCode = "PACK-1234"
            },
            null,
            0,
            false,
            Catalog("2026.11.20"));

        Assert.Equal(installed, item.InstalledAmongVersion);
        Assert.False(item.HasGameVersionMismatch);
        Assert.False(item.ShowInstalledGameVersionDetails);
    }

    [Fact]
    public async Task TemporaryRefreshDuringRepairNeverShowsOldRowAsReady()
    {
        var item = Item();
        var flow = CreateFlow(out var service);
        service.Checks.Enqueue(NeedsRepair());
        // Nowy wpis (nowe InstanceId) po naprawie — sprawdzamy go, nie usunięty stary.
        service.Checks.Enqueue(new ModPackRepairCheckResult
        {
            InstanceId = "instance-2",
            InstalledAmongVersion = "2026.11.20",
            RequiredAmongVersion = "2026.11.20"
        });
        service.Repairs.Enqueue(new ModPackInstallResult { InstanceId = "instance-2", Success = true });
        await flow.CheckAsync(item, new ModPack { PackCode = "PACK-1234" });

        var repair = flow.RepairAsync(item, () => true);
        await service.RepairEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Odświeżenie listy w trakcie zbudowałoby nowy wiersz z tym samym (starym) ID i pustym stanem —
        // nie może on udawać gotowego zestawu, dopóki sprawdzenie nie potwierdzi nowego wpisu.
        Assert.True(item.IsRepairPaused);
        Assert.False(item.ShowStatusInstalled);
        Assert.False(item.ShowLaunchPack);
        Assert.True(flow.IsRepairStarted);

        service.RepairGate.SetResult();
        var result = await repair.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ModPackRepairOutcomeKind.Success, result.Outcome.Kind);
        Assert.Equal("PACK-1234", result.PackCode);
        Assert.False(item.IsRepairPaused);
        Assert.True(item.ShowLaunchPack);
        Assert.True(item.ShowStatusInstalled);
        Assert.False(flow.IsRepairStarted);
    }

    [Fact]
    public void RecheckIsOfferedWhenRepairCannotStartInsteadOfASilentNoop()
    {
        var item = Item();
        item.ApplyRepairCheck(new ModPackRepairCheckResult
        {
            InstanceId = "instance-1",
            NeedsRepair = true,
            CanRepair = false,
            ErrorCode = "mod_pack_repair_map_mismatch"
        });

        Assert.False(item.CanStartRepair);
        Assert.True(item.CanRecheckRepair);
        Assert.True(item.ShowRepairUnavailable);
    }

    [Fact]
    public void RecheckIsNotOfferedWhileARepairIsRunning()
    {
        var item = Item();
        item.ApplyRepairCheck(new ModPackRepairCheckResult
        {
            InstanceId = "instance-1",
            ErrorCode = "mod_pack_repair_in_progress",
            CanRepair = false
        });

        Assert.False(item.CanRecheckRepair);
    }

    [Fact]
    public void RepairStartedFlagIsNotSetWhenTheRepairCannotRun()
    {
        // Blokada listy żyje tylko w trakcie naprawy — bez wybranego sprawdzenia nic nie zostaje zablokowane.
        var flow = CreateFlow(out _);
        Assert.False(flow.IsRepairStarted);

        var result = flow.RepairAsync(Item(), () => true).GetAwaiter().GetResult();

        Assert.Equal("mod_pack_repair_check_required", result.Outcome.ErrorCode);
        Assert.False(flow.IsRepairStarted);
    }

    [Fact]
    public void DrawerHidesOriginChipWhileRepairIsUnfinished()
    {
        var axaml = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Views", "PackInstanceDetailDrawer.axaml"));
        var binding = axaml.IndexOf("SelectedPackOriginLabel", StringComparison.Ordinal);
        Assert.True(binding > 0);
        var chipStart = axaml.LastIndexOf("<Border", binding, StringComparison.Ordinal);
        var chip = axaml[chipStart..axaml.IndexOf("</Border>", binding, StringComparison.Ordinal)];
        // Wstrzymany wpis ma origin stanu naprawy — chip źródła mówiłby „Utworzony ręcznie".
        Assert.Contains("IsRepairPaused", chip);
    }

    [Fact]
    public void DrawerNeverSwallowsTheStartActionWhileARepairIsPossible()
    {
        var axaml = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Views", "PackInstanceDetailDrawer.axaml"));
        var start = axaml.IndexOf("Command=\"{Binding $parent[local:PackInstanceDetailDrawer].DataContext.RepairPackInstanceCommand}\"", StringComparison.Ordinal);
        Assert.True(start > 0);
        var buttonStart = axaml.LastIndexOf("<Button", start, StringComparison.Ordinal);
        var button = axaml[buttonStart..axaml.IndexOf("</Button>", start, StringComparison.Ordinal)];
        // „Napraw/Ponów naprawę" pokazujemy dokładnie wtedy, gdy może zadziałać (wstrzymany albo uszkodzony).
        Assert.Contains("IsVisible=\"{Binding CanStartRepair}\"", button);
    }

    [Fact]
    public void EpicOnlyReasonIsShownInTheCheckErrorPathToo()
    {
        var axaml = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Views", "PackInstanceDetailDrawer.axaml"));
        var card = axaml.IndexOf("IsVisible=\"{Binding ShowRepairCheckError}\"", StringComparison.Ordinal);
        Assert.True(card > 0);
        var cardEnd = axaml.IndexOf("</Border>", card, StringComparison.Ordinal);
        Assert.Contains("RepairEpicOnlyReason", axaml[card..cardEnd]);

        // Ukrycie akcji wstrzymanego wpisu (zmiana nazwy plików odtworzy je od nowa i skasuje stan naprawy).
        var rename = axaml.IndexOf("DataContext.RenamePackInstanceCommand", StringComparison.Ordinal);
        Assert.True(rename > 0);
        var renameStart = axaml.LastIndexOf("<Button", rename, StringComparison.Ordinal);
        var again = axaml.IndexOf("</Button>", rename, StringComparison.Ordinal);
        Assert.Contains("IsRepairPaused, Converter={x:Static BoolConverters.Not}", axaml[renameStart..again]);
    }

    [Fact]
    public void RecheckActionIsWiredToItsCommand()
    {
        var axaml = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Views", "PackInstanceDetailDrawer.axaml"));
        Assert.Contains("DataContext.RecheckPackInstanceCommand", axaml);
        Assert.Contains("UI.Packs.Repair.RecheckAction", axaml);
        Assert.Contains("RepairEpicOnlyReason", axaml);

        var vm = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.ModInstances.cs"));
        Assert.Contains("RecheckPackInstanceCommand = ReactiveCommand.CreateFromTask(RecheckSelectedPackInstanceAsync)", vm);
    }

    private static ModConfiguration Catalog(string amongVersion) =>
        new()
        {
            Id = 12,
            ModType = "full",
            ModVersion = "1.2.3",
            AmongVersion = amongVersion,
            AvailableReleases = new List<ModRelease> { new() { Version = "1.2.3", AmongVersion = amongVersion } }
        };

    private static ModPackRepairCheckResult NeedsRepair() => new()
    {
        InstanceId = "instance-1",
        NeedsRepair = true,
        CanRepair = true,
        InstalledAmongVersion = "2026.11.10",
        RequiredAmongVersion = "2026.11.20",
        CheckToken = "token"
    };

    // Etykiety wiersza mają polski fallback także bez formatki (własny serwis, bez globalnej zmiany języka).
    private static void RestoreLabels() => SUSModder.Tests.Support.ItemLabels.Initialize(
        new SUSModder.Services.Localization.LocalizationService(), "pl");

    private static ModPackRepairFlow CreateFlow(out FakeRepairService service)
    {
        service = new FakeRepairService();
        var localization = new SUSModder.Services.Localization.LocalizationService();
        localization.ChangeCulture("pl");
        return new ModPackRepairFlow(
            service,
            localization,
            (_, _, _, _) => Task.FromResult(true),
            (_, _) => Task.CompletedTask);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }

    private sealed class FakeRepairService : IModPackRepairService
    {
        public Queue<ModPackRepairCheckResult> Checks { get; } = new();
        public Queue<ModPackInstallResult> Repairs { get; } = new();
        public TaskCompletionSource RepairEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Naprawa czeka, aż test zmierzy stan wiersza w trakcie.
        public TaskCompletionSource RepairGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ModPackRepairCheckResult> CheckAsync(
            string instanceId,
            ModPack pack,
            System.Threading.CancellationToken ct = default) =>
            Task.FromResult(Checks.Count > 0
                ? Checks.Dequeue()
                : new ModPackRepairCheckResult { InstanceId = instanceId });

        public async Task<ModPackInstallResult> RepairAsync(
            string instanceId,
            ModPack pack,
            string checkToken,
            bool userConsented,
            IProgress<(int percent, string message)>? progress = null,
            ModManagerUserCallbacks? callbacks = null,
            System.Threading.CancellationToken ct = default)
        {
            RepairEntered.TrySetResult();
            await RepairGate.Task;
            return Repairs.Count > 0
                ? Repairs.Dequeue()
                : new ModPackInstallResult { InstanceId = instanceId, Success = false, ErrorMessage = "mod_pack_repair_failed" };
        }
    }
}