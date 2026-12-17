using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Services.Localization;
using SUSModder.ViewModels;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Wpis wstrzymany naprawą (<c>repair_in_progress</c>): nie jest gotowym zestawem, widać go po restarcie
/// i można ponowić naprawę. Rekord zachowuje kod paczki, więc ponowienie odnajduje ten sam zestaw.
/// </summary>
// Współdzieli statyczną lokalizację ModInstanceItem (ItemLabels.Initialize), więc nie może biec
// równolegle z innymi klasami modyfikującymi ten sam stan.
[Collection("Pack repair view")]
public sealed class ModPackRepairPausedTests
{
    private static ModInstance Paused() => new()
    {
        InstanceId = "instance-1",
        DisplayName = "Test pack",
        BaseModName = "Test mod",
        FullModVersion = "1.2.3",
        AmongVersion = "2026.11.10",
        Platform = "steam",
        Origin = ModInstanceOrigins.RepairInProgress,
        RepairPausedOrigin = ModInstanceOrigins.SharedPack,
        SourcePackCode = "PACK-1234"
    };

    private static ModInstanceItem CreateItem(ModInstance instance) => new(instance, null, 0, false);

    private static ModPack CreatePack() => new() { PackCode = "PACK-1234", ModName = "Test pack" };

    /// <summary>ModInstanceItem traci lokalizację przy starcie aplikacji; bez niej nie ma ŻADNEJ etykiety.</summary>
    private static void RestoreLabels() => Support.ItemLabels.Initialize(new LocalizationService());

    private static ModPackRepairCheckResult Check() => new()
    {
        InstanceId = "instance-1",
        NeedsRepair = true,
        CanRepair = true,
        FullModVersion = "1.2.3",
        InstalledAmongVersion = "2026.11.20",
        RequiredAmongVersion = "2026.11.20",
        CheckToken = "checked-token"
    };

    private static ModPackRepairCheckResult ErrorCheck(string instanceId, string errorCode) => new()
    {
        InstanceId = instanceId,
        ErrorCode = errorCode,
        CanRepair = false
    };

    [Fact]
    public void PausedEntryIsShownAsUnfinishedAndNeverAsReady()
    {
        RestoreLabels();
        var instance = Paused();
        var item = CreateItem(instance);

        Assert.Equal(ModInstanceOrigins.RepairInProgress, item.Instance.Origin);
        Assert.True(item.IsRepairPaused);
        Assert.False(item.ShowLaunchPack);
        Assert.False(item.ShowUpdatePack);
        Assert.False(item.IsLaunchAvailable);
        Assert.False(item.IsBulkEligible);
        Assert.Equal("Naprawa nie została ukończona", item.PackStatusBadge);
    }

    [Fact]
    public void UpdateBadgeNeverOutranksThePausedState()
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        item.HasUpdateAvailable = true;

        Assert.Equal("Naprawa nie została ukończona", item.PackStatusBadge);
        Assert.False(item.ShowUpdatePack);
        Assert.False(item.ShowStatusUpdate);
        Assert.False(item.ShowLaunchPack);
    }

    [Fact]
    public void PausedEntryNeverShowsPlainRepairOrLaunchActions()
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        item.HasUpdateAvailable = true;

        Assert.False(item.ShowRepairStartAction);
        Assert.False(item.ShowLaunchPack);
        Assert.False(item.IsLaunchAvailable);
        Assert.Equal("Ponów naprawę", item.RepairActionLabel);
    }

    [Fact]
    public async Task PausedEntryOffersResumeAndNeverPlainRepair()
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        var flow = CreateFlow(out var service);
        service.Checks.Enqueue(Check());

        await flow.CheckAsync(item, CreatePack());

        Assert.True(item.ShowRepairRequired);
        Assert.True(item.CanStartRepair);
        Assert.True(item.ShowRepairResumeAction);
        Assert.False(item.ShowRepairStartAction);
        Assert.Equal("Ponów naprawę", item.RepairActionLabel);
        // Wstrzymany wpis nie ma plików na dysku, więc uruchomienie nie może być dostępne.
        Assert.False(item.IsLaunchAvailable);
        Assert.False(item.ShowLaunchPack);
    }

    [Fact]
    public async Task DeclinedResumeKeepsTheEntryPausedAndUnchanged()
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        var flow = CreateFlow(out var service, confirmed: false);
        service.Checks.Enqueue(Check());

        await flow.CheckAsync(item, CreatePack());
        var outcome = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Declined, outcome.Outcome.Kind);
        Assert.Empty(service.RepairCalls);
        Assert.True(item.IsRepairPaused);
        Assert.False(item.ShowUpdatePack);
        Assert.False(item.IsLaunchAvailable);
    }

    [Fact]
    public async Task ResumeThatFailsRechecksAndStaysPausedForAnotherTry()
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        var flow = CreateFlow(out var service);
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(Check());
        service.Repairs.Enqueue(new ModPackInstallResult
        {
            InstanceId = "instance-1",
            Success = false,
            ErrorMessage = "mod_pack_repair_failed"
        });

        await flow.CheckAsync(item, CreatePack());
        var outcome = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, outcome.Outcome.Kind);
        // Po błędzie stan nie może zniknąć: ten sam przycisk ma co ponowić.
        Assert.True(item.IsRepairPaused);
        Assert.True(item.CanStartRepair);
        Assert.True(item.ShowRepairResumeAction);
        Assert.False(item.ShowLaunchPack);
        Assert.False(item.IsLaunchAvailable);
    }

    [Fact]
    public async Task OrdinaryPackStillOffersPlainRepairAction()
    {
        RestoreLabels();
        var instance = Paused();
        instance.Origin = ModInstanceOrigins.SharedPack;
        instance.RepairPausedOrigin = null;
        var item = CreateItem(instance);
        var flow = CreateFlow(out var service);
        service.Checks.Enqueue(Check());

        await flow.CheckAsync(item, CreatePack());

        Assert.False(item.IsRepairPaused);
        Assert.True(item.ShowLaunchPack);
        Assert.True(item.ShowRepairStartAction);
        Assert.False(item.ShowRepairResumeAction);
        Assert.Equal("Napraw zestaw", item.RepairActionLabel);
    }

    [Fact]
    public async Task PausedEntryFoundAfterRestartCanBeResumedWithTheSameSourcePack()
    {
        // Po restarcie lista buduje się z GetAllInstancesIncludingRepairing, a kandydatem jest każdy
        // wpis z zapisanym kodem paczki — także wstrzymany (origin to już stan naprawy).
        RestoreLabels();
        var items = BuildCandidatesLazily(new[] { Paused() });
        var item = Assert.Single(items);
        var flow = CreateFlow(out var service);
        var pack = CreatePack();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(new ModPackRepairCheckResult
        {
            InstanceId = "instance-1",
            InstalledAmongVersion = "2026.11.20",
            RequiredAmongVersion = "2026.11.20"
        });
        service.Repairs.Enqueue(new ModPackInstallResult { InstanceId = "instance-1", Success = true });

        await flow.CheckAsync(item, pack);
        var outcome = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Success, outcome.Outcome.Kind);
        var call = Assert.Single(service.RepairCalls);
        Assert.Same(pack, call.Pack);
        Assert.Equal("instance-1", call.InstanceId);
        Assert.True(call.UserConsented);
    }

    [Theory]
    [InlineData("pl", "Naprawa nie została ukończona", "Ponów naprawę")]
    [InlineData("en", "Repair was not finished", "Resume repair")]
    public void PausedStateAndActionAreLocalizedWithoutJargon(
        string culture,
        string expectedTitle,
        string expectedAction)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        Assert.Equal(expectedTitle, loc.Get("UI.Packs.Repair.PausedTitle"));
        Assert.Equal(expectedTitle, loc.Get("UI.Packs.Repair.PausedBadge"));
        Assert.Equal(expectedAction, loc.Get("UI.Packs.Repair.ResumeAction"));

        // Wstrzymany wpis mógł nie mieć plików, ale mógł też zatrzymać się w połowie (stan po awarii) — komunikat
        // mówi więc tylko „nie można uruchomić", bez twierdzenia, że folder zawsze już usunięto.
        var message = loc.Get("UI.Packs.Repair.PausedMessage");
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.DoesNotContain("usunięt", message, StringComparison.OrdinalIgnoreCase);
        foreach (var forbidden in new[] { "manifest", "ACF", "branch", "probe", "rejestr", "sygnatura", "dryf", "repair_in_progress", "UI.Packs.Repair" })
            Assert.DoesNotContain(forbidden, message, StringComparison.OrdinalIgnoreCase);

        var checkFailed = loc.Get("UI.Packs.Repair.PausedCheckFailed");
        Assert.False(string.IsNullOrWhiteSpace(checkFailed));
        foreach (var forbidden in new[] { "manifest", "ACF", "branch", "probe", "rejestr", "sygnatura", "dryf", "repair_in_progress", "UI.Packs.Repair" })
            Assert.DoesNotContain(forbidden, checkFailed, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("pack_unavailable")]
    [InlineData("mod_pack_repair_check_failed")]
    public async Task PausedEntryWhoseCheckFailsStaysUnfinishedAndOffersRecheck(string errorCode)
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        var flow = CreateFlow(out var service);
        service.Checks.Enqueue(ErrorCheck("instance-1", errorCode));

        await flow.CheckAsync(item, CreatePack());

        // Brak potwierdzonego wyniku nie może udawać, że naprawa jest skończona ani straszyć usuniętym folderem.
        Assert.True(item.IsRepairPaused);
        Assert.Equal("Naprawa nie została ukończona", item.PackStatusBadge);
        Assert.False(item.ShowRepairRequired);
        Assert.True(item.IsRepairPausedCheckFailed);
        Assert.True(item.CanRecheckRepair);
        Assert.False(item.ShowLaunchPack);
        Assert.False(item.IsLaunchAvailable);
        Assert.Equal(new LocalizationService().Get("UI.Packs.Repair.PausedCheckFailed"),
            item.RepairPausedMessage);
    }

    [Fact]
    public async Task SuccessfulResumeClearsThePausedStateAndTheFailureMessage()
    {
        RestoreLabels();
        var item = CreateItem(Paused());
        var flow = CreateFlow(out var service);
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(new ModPackRepairCheckResult
        {
            InstanceId = "instance-1",
            InstalledAmongVersion = "2026.11.20",
            RequiredAmongVersion = "2026.11.20"
        });
        service.Repairs.Enqueue(new ModPackInstallResult { InstanceId = "instance-1", Success = true });

        await flow.CheckAsync(item, CreatePack());
        var outcome = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Success, outcome.Outcome.Kind);
        // Wiersz nie twierdzi już „sprawdzenie się nie udało". Origin w bazie aktualizuje odświeżenie listy,
        // więc sam wpis może jeszcze nieść zapisany stan naprawy — ale komunikat błędu sprawdzenia znika.
        Assert.False(item.IsRepairPausedCheckFailed);
        Assert.NotEqual(new LocalizationService().Get("UI.Packs.Repair.PausedCheckFailed"),
            item.RepairPausedMessage);
    }

    /// <summary>Ta sama reguła kandydatów co CheckPackRepairStatesAsync (bez wysyłania paczki przez sieć).</summary>
    private static List<ModInstanceItem> BuildCandidatesLazily(IEnumerable<ModInstance> instances)
    {
        var result = new List<ModInstanceItem>();
        foreach (var instance in instances)
            result.Add(CreateItem(instance));

        Assert.All(result, item => Assert.True(
            !string.IsNullOrWhiteSpace(item.Instance.SourcePackCode) &&
            (item.IsRepairPaused || ModInstanceOrigins.IsUserPack(item.Origin))));
        return result;
    }

    private static ModPackRepairFlow CreateFlow(out FakeRepairService service, bool confirmed = true)
    {
        var localization = new LocalizationService();
        localization.ChangeCulture("pl");
        service = new FakeRepairService();
        var flow = new ModPackRepairFlow(
            service,
            localization,
            (_, _, _, _) => Task.FromResult(confirmed),
            (_, _) => Task.CompletedTask);
        return flow;
    }

    private sealed class FakeRepairService : IModPackRepairService
    {
        public Queue<ModPackRepairCheckResult> Checks { get; } = new();
        public Queue<ModPackInstallResult> Repairs { get; } = new();
        public List<RepairCall> RepairCalls { get; } = [];

        public Task<ModPackRepairCheckResult> CheckAsync(
            string instanceId,
            ModPack pack,
            CancellationToken ct = default)
        {
            return Task.FromResult(Checks.Count > 0
                ? Checks.Dequeue()
                : new ModPackRepairCheckResult { InstanceId = instanceId, CanRepair = false });
        }

        public Task<ModPackInstallResult> RepairAsync(
            string instanceId,
            ModPack pack,
            string checkToken,
            bool userConsented,
            IProgress<(int percent, string message)>? progress = null,
            ModManagerUserCallbacks? callbacks = null,
            CancellationToken ct = default)
        {
            RepairCalls.Add(new RepairCall(instanceId, pack, checkToken, userConsented));
            return Task.FromResult(Repairs.Count > 0
                ? Repairs.Dequeue()
                : new ModPackInstallResult { InstanceId = instanceId, Success = false, ErrorMessage = "mod_pack_repair_failed" });
        }
    }

    private sealed record RepairCall(string InstanceId, ModPack Pack, string Token, bool UserConsented);
}