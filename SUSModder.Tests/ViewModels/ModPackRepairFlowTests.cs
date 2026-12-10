using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using SUSModder.ViewModels;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.ViewModels;

// Współdzieli statyczną lokalizację ModInstanceItem (ItemLabels.Initialize), więc nie może biec
// równolegle z innymi klasami modyfikującymi ten sam stan.
[Collection("Pack repair view")]

public sealed class ModPackRepairFlowTests
{
    [Fact]
    public async Task MismatchCheckShowsRepairActionAndBothGameVersions()
    {
        var (flow, service, _) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());

        await flow.CheckAsync(item, CreatePack());

        Assert.True(item.ShowRepairRequired);
        Assert.True(item.CanStartRepair);
        Assert.False(item.ShowRepairUnavailable);
        Assert.Equal("2026.11.10", item.RepairInstalledVersion);
        Assert.Equal("2026.11.20", item.RepairRequiredVersion);
        Assert.Equal("2026.11.10", item.RepairCheck!.InstalledAmongVersion);
        Assert.Equal("2026.11.20", item.RepairCheck.RequiredAmongVersion);
    }

    [Fact]
    public async Task RefusalDoesNotCallRepair()
    {
        var (flow, service, _) = CreateFlow(confirm: false);
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Declined, outcomeResult.Outcome.Kind);
        Assert.Equal(1, service.ConfirmCalls);
        Assert.Empty(service.RepairCalls);
        Assert.True(item.CanStartRepair);
    }

    [Fact]
    public async Task ConsentCallsRepairWithCheckedTokenAndRequiresVerifiedRecheck()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        var pack = CreatePack();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(NoRepair(item.InstanceId));
        service.Repairs.Enqueue(Success(item.InstanceId));
        await flow.CheckAsync(item, pack);

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Success, outcomeResult.Outcome.Kind);
        var call = Assert.Single(service.RepairCalls);
        Assert.Equal(item.InstanceId, call.InstanceId);
        Assert.Same(pack, call.Pack);
        Assert.Equal("checked-token", call.Token);
        Assert.True(call.UserConsented);
        Assert.NotNull(call.Progress);
        Assert.False(item.ShowRepairRequired);
        Assert.False(item.CanStartRepair);
        Assert.Contains(messages, message => message.Title == "Zestaw naprawiony");
    }

    [Fact]
    public async Task UnsupportedPlatformShowsReasonAndNeverCallsRepair()
    {
        var localization = new LocalizationService();
        localization.ChangeCulture("pl");
        var (flow, service, _) = CreateFlow(localization: localization);
        var item = CreateItem();
        service.Checks.Enqueue(Check(canRepair: false, errorCode: "mod_pack_repair_platform_unsupported"));
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.True(item.ShowRepairRequired);
        Assert.True(item.ShowRepairUnavailable);
        Assert.False(item.CanStartRepair);
        Assert.Equal(ModPackRepairOutcomeKind.Unavailable, outcomeResult.Outcome.Kind);
        Assert.Empty(service.RepairCalls);
        Assert.Equal(0, service.ConfirmCalls);
        var reason = ModPackRepairMessages.Error(localization, outcomeResult.Outcome.ErrorCode);
        Assert.Contains("Zainstaluj jako nowy zestaw", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("only for Steam", reason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mod_pack_repair_platform_unsupported", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangedSelectionAfterConsentDoesNotCallRepair()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(Check());
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => false);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, outcomeResult.Outcome.Kind);
        Assert.Equal("mod_pack_repair_target_changed", outcomeResult.Outcome.ErrorCode);
        Assert.Empty(service.RepairCalls);
        Assert.Contains(messages, message => message.Title == "Nie udało się naprawić");
    }

    [Fact]
    public async Task CoreTargetChangedErrorIsLocalizedAndNeverShownAsSuccess()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(Check());
        service.Repairs.Enqueue(Failure(item.InstanceId, "mod_pack_repair_target_changed"));
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, outcomeResult.Outcome.Kind);
        Assert.Equal("mod_pack_repair_target_changed", outcomeResult.Outcome.ErrorCode);
        Assert.DoesNotContain(messages, message => message.Title == "Zestaw naprawiony");
        Assert.Contains(messages, message =>
            message.Title == "Nie udało się naprawić" &&
            message.Body.Contains("zmieniły się", StringComparison.Ordinal) &&
            !message.Body.Contains("mod_pack_repair_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailureDoesNotClaimThatFilesWereLeftUnchanged()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(Check());
        service.Repairs.Enqueue(Failure(item.InstanceId, "mod_pack_repair_failed"));
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, outcomeResult.Outcome.Kind);
        var failure = Assert.Single(messages);
        Assert.Equal("Nie udało się naprawić", failure.Title);
        Assert.Contains("mogły zostać zmienione", failure.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("mod_pack_repair_failed", failure.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SuccessResultWithoutSuccessfulRecheckIsNotShownAsSuccess()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(Check());
        service.Repairs.Enqueue(Success(item.InstanceId));
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, outcomeResult.Outcome.Kind);
        Assert.Equal("mod_pack_repair_incomplete", outcomeResult.Outcome.ErrorCode);
        Assert.DoesNotContain(messages, message => message.Title == "Zestaw naprawiony");
    }

    [Fact]
    public async Task FailedRecheckAfterReportedSuccessIsNotShownAsSuccess()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(ErrorCheck(item.InstanceId, "mod_pack_repair_check_failed"));
        service.Repairs.Enqueue(Success(item.InstanceId));
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, outcomeResult.Outcome.Kind);
        Assert.Equal("mod_pack_repair_recheck_failed", outcomeResult.Outcome.ErrorCode);
        Assert.DoesNotContain(messages, message => message.Title == "Zestaw naprawiony");
    }

    [Fact]
    public async Task MissingCheckTokenDoesNotCallRepairOrAskForConsent()
    {
        var (flow, service, _) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check(token: null));
        await flow.CheckAsync(item, CreatePack());

        var outcomeResult = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Unavailable, outcomeResult.Outcome.Kind);
        Assert.False(item.CanStartRepair);
        Assert.Equal(0, service.ConfirmCalls);
        Assert.Empty(service.RepairCalls);
    }

    [Fact]
    public async Task ConcurrentRepairIsBlockedAndBusyStateIsKeptUntilFinish()
    {
        var (flow, service, _) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(NoRepair(item.InstanceId));
        service.Repairs.Enqueue(Success(item.InstanceId));
        service.RepairGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await flow.CheckAsync(item, CreatePack());

        var first = flow.RepairAsync(item, () => true);
        await service.RepairEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(item.IsRepairing);
        Assert.True(item.IsBusy);
        Assert.False(item.CanStartRepair);

        var second = await flow.RepairAsync(item, () => true);
        Assert.Equal(ModPackRepairOutcomeKind.Unavailable, second.Outcome.Kind);
        Assert.Equal("mod_pack_repair_in_progress", second.Outcome.ErrorCode);
        Assert.Single(service.RepairCalls);

        service.RepairGate!.SetResult();
        var firstOutcome = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ModPackRepairOutcomeKind.Success, firstOutcome.Outcome.Kind);
        Assert.False(item.IsRepairing);
        Assert.False(item.IsBusy);
    }

    [Fact]
    public async Task SuccessWithNewCoreInstanceIdRechecksTheNewEntryAndSelectsItByPackCode()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        // Ponowne sprawdzenie pyta o NOWY wpis, który utworzyła naprawa, nie o usunięty stary.
        service.Checks.Enqueue(NoRepair("instance-1"));
        service.Repairs.Enqueue(Success("instance-2"));
        await flow.CheckAsync(item, CreatePack());

        var result = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Success, result.Outcome.Kind);
        Assert.Equal("PACK-1234", result.PackCode);
        Assert.Equal("instance-1", service.CheckCalls[0]);
        Assert.Equal("instance-2", service.CheckCalls[1]);
        Assert.False(item.ShowRepairRequired);
        Assert.True(item.ShowLaunchPack);
        Assert.False(item.IsRepairPaused);
        Assert.Contains(messages, message => message.Title == "Zestaw naprawiony");
    }

    [Fact]
    public async Task MismatchedRecheckEntryIsNotReportedAsTheExactRepair()
    {
        var (flow, service, messages) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(ErrorCheck("instance-3", "mod_pack_repair_check_failed"));
        service.Repairs.Enqueue(Success("instance-2"));
        await flow.CheckAsync(item, CreatePack());

        var result = await flow.RepairAsync(item, () => true);

        Assert.Equal(ModPackRepairOutcomeKind.Failed, result.Outcome.Kind);
        Assert.Equal("mod_pack_repair_check_failed", result.Outcome.ErrorCode);
        Assert.Equal("instance-2", Assert.Single(service.CheckCalls.Skip(1)));
        Assert.DoesNotContain(messages, message => message.Title == "Zestaw naprawiony");
        Assert.False(item.ShowLaunchPack);
    }

    [Fact]
    public async Task RepairInProgressEntryIsNotLaunchableUntilVerified()
    {
        var (flow, service, _) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(NoRepair("instance-2"));
        service.Repairs.Enqueue(Success("instance-2"));
        service.RepairGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await flow.CheckAsync(item, CreatePack());

        var repair = flow.RepairAsync(item, () => true);
        await service.RepairEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Stare pliki są już usuwane, a lista może się odświeżyć: wiersz nie może udawać gotowego zestawu.
        Assert.True(item.IsRepairPaused);
        Assert.False(item.ShowLaunchPack);
        Assert.False(item.ShowStatusInstalled);
        Assert.False(item.IsLaunchAvailable);

        service.RepairGate.SetResult();
        var result = await repair.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ModPackRepairOutcomeKind.Success, result.Outcome.Kind);
        Assert.False(item.IsRepairPaused);
        Assert.True(item.ShowLaunchPack);
    }

    [Fact]
    public async Task EpicVanillaUnavailableSaysTheGameComesOnlyFromEpic()
    {
        var localization = new LocalizationService();
        localization.ChangeCulture("pl");
        SUSModder.Tests.Support.ItemLabels.Initialize(localization);
        var (flow, service, _) = CreateFlow(localization: localization);
        var item = CreateItem();
        service.Checks.Enqueue(Check(canRepair: false, errorCode: "mod_pack_repair_epic_vanilla_unavailable"));
        await flow.CheckAsync(item, CreatePack());

        Assert.True(item.ShowRepairEpicOnlyReason);
        Assert.Equal(localization.Get("UI.Packs.Repair.Errors.EpicGameOnly"), item.RepairEpicOnlyReason);
        Assert.DoesNotContain("mogły", item.RepairEpicOnlyReason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mod_pack_repair", item.RepairEpicOnlyReason, StringComparison.Ordinal);
        Assert.True(item.CanRecheckRepair);
        // Neutralne „nie rozpoczęto" zostaje prawdą: naprawa nie usunęła żadnych plików.
        Assert.Contains("nie została rozpoczęta", item.RepairEpicOnlyReason, StringComparison.OrdinalIgnoreCase);
        // Ogólny błąd („mogły zostać zmienione") nie dokłada się obok jedynego prawdziwego powodu.
        Assert.Equal(string.Empty, item.RepairReason);
    }

    [Theory]
    [InlineData("pl", "naprawa nie została rozpoczęta", "nie jest teraz możliwa")]
    [InlineData("en", "Repair was not started", "isn't now possible")]
    public async Task EpicVanillaUnavailableIsNeutralAndNeverDuplicated(
        string culture,
        string expectedNeutral,
        string forbidden)
    {
        var localization = new LocalizationService();
        localization.ChangeCulture(culture);
        SUSModder.Tests.Support.ItemLabels.Initialize(new LocalizationService(), culture);
        var (flow, service, _) = CreateFlow(localization: localization);
        var item = CreateItem();
        service.Checks.Enqueue(Check(canRepair: false, errorCode: "mod_pack_repair_epic_vanilla_unavailable"));
        await flow.CheckAsync(item, CreatePack());

        Assert.True(item.ShowRepairEpicOnlyReason);
        Assert.True(item.ShowRepairUnavailable);
        Assert.Contains(expectedNeutral, item.RepairEpicOnlyReason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbidden, item.RepairEpicOnlyReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, item.RepairReason);
        Assert.DoesNotContain("mogły", item.RepairEpicOnlyReason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("may have", item.RepairEpicOnlyReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifiedRepairNeverHidesALaterVersionMismatch()
    {
        var (flow, service, _) = CreateFlow();
        var item = CreateItem();
        service.Checks.Enqueue(Check());
        service.Checks.Enqueue(NoRepair(item.InstanceId));
        service.Repairs.Enqueue(Success(item.InstanceId));

        await flow.CheckAsync(item, CreatePack());
        var outcome = await flow.RepairAsync(item, () => true);
        Assert.Equal(ModPackRepairOutcomeKind.Success, outcome.Outcome.Kind);
        Assert.False(item.ShowRepairRequired);

        // Nowe sprawdzenie z Core (np. gra się zaktualizowała) musi znowu pokazać niezgodność — wcześniejsze
        // „potwierdzone" nie może jej wyciszyć.
        service.Checks.Enqueue(Check());
        await flow.CheckAsync(item, CreatePack());

        Assert.True(item.ShowRepairRequired);
        Assert.False(item.PackCompatIsReady);
        Assert.True(item.PackCompatHasMismatch);
    }

    private static (ModPackRepairFlow Flow, FakeRepairService Service, List<Message> Messages) CreateFlow(
        bool confirm = true,
        ILocalizationService? localization = null)
    {
        // Własny polski serwis dla każdego testu: bez globalnej zmiany języka, która wyciekałaby do innych.
        localization ??= Polish();
        if (localization.CurrentCulture != "pl")
            localization.ChangeCulture("pl");
        var service = new FakeRepairService();
        var messages = new List<Message>();
        var flow = new ModPackRepairFlow(
            service,
            localization,
            (_, _, _, _) =>
            {
                service.ConfirmCalls++;
                return Task.FromResult(confirm);
            },
            (title, message) =>
            {
                messages.Add(new Message(title, message));
                return Task.CompletedTask;
            });
        return (flow, service, messages);
    }

    private static LocalizationService Polish()
    {
        var localization = new LocalizationService();
        localization.ChangeCulture("pl");
        return localization;
    }

    private static ModInstanceItem CreateItem() => new(
        new ModInstance
        {
            InstanceId = "instance-1",
            DisplayName = "Test pack",
            BaseModName = "Test mod",
            FullModVersion = "1.2.3",
            AmongVersion = "2026.11.10",
            Platform = "steam",
            Origin = ModInstanceOrigins.SharedPack,
            SourcePackCode = "PACK-1234"
        },
        null,
        0,
        false);

    private static ModPack CreatePack() => new() { PackCode = "PACK-1234", ModName = "Test pack" };

    private static ModPackRepairCheckResult Check(
        bool canRepair = true,
        string? errorCode = null,
        string? token = "checked-token") => new()
    {
        InstanceId = "instance-1",
        NeedsRepair = true,
        CanRepair = canRepair,
        ErrorCode = errorCode,
        FullModVersion = "1.2.3",
        InstalledAmongVersion = "2026.11.10",
        RequiredAmongVersion = "2026.11.20",
        CheckToken = token
    };

    private static ModPackRepairCheckResult NoRepair(string instanceId) => new()
    {
        InstanceId = instanceId,
        FullModVersion = "1.2.3",
        InstalledAmongVersion = "2026.11.20",
        RequiredAmongVersion = "2026.11.20"
    };

    private static ModPackRepairCheckResult ErrorCheck(string instanceId, string errorCode) => new()
    {
        InstanceId = instanceId,
        ErrorCode = errorCode,
        CanRepair = false
    };

    private static ModPackInstallResult Success(string instanceId) => new()
    {
        InstanceId = instanceId,
        Success = true
    };

    private static ModPackInstallResult Failure(string instanceId, string errorCode) => new()
    {
        InstanceId = instanceId,
        Success = false,
        ErrorMessage = errorCode
    };

    private sealed record Message(string Title, string Body);

    private sealed class FakeRepairService : IModPackRepairService
    {
        public Queue<ModPackRepairCheckResult> Checks { get; } = new();
        public Queue<ModPackInstallResult> Repairs { get; } = new();
        public List<RepairCall> RepairCalls { get; } = [];
        public List<string> CheckCalls { get; } = [];
        public int ConfirmCalls { get; set; }
        public TaskCompletionSource? RepairGate { get; set; }
        public TaskCompletionSource RepairEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ModPackRepairCheckResult> CheckAsync(
            string instanceId,
            ModPack pack,
            CancellationToken ct = default)
        {
            CheckCalls.Add(instanceId);
            return Task.FromResult(Checks.Count > 0 ? Checks.Dequeue() : NoRepair(instanceId));
        }

        public async Task<ModPackInstallResult> RepairAsync(
            string instanceId,
            ModPack pack,
            string checkToken,
            bool userConsented,
            IProgress<(int percent, string message)>? progress = null,
            ModManagerUserCallbacks? callbacks = null,
            CancellationToken ct = default)
        {
            RepairCalls.Add(new RepairCall(instanceId, pack, checkToken, userConsented, progress));
            RepairEntered.TrySetResult();
            if (RepairGate != null)
                await RepairGate.Task;
            return Repairs.Count > 0 ? Repairs.Dequeue() : Failure(instanceId, "mod_pack_repair_failed");
        }
    }

    private sealed record RepairCall(
        string InstanceId,
        ModPack Pack,
        string Token,
        bool UserConsented,
        IProgress<(int percent, string message)>? Progress);
}
