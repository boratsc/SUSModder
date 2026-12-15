using SUSModder.Core.Diagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.Services;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.ViewModels;

public partial class MainWindowViewModel
{
    private ModPackRepairFlow? _modPackRepairFlow;
    private readonly SemaphoreSlim _packRepairCheckSemaphore = new(1, 1);
    // Callback sprawdzenia lokalnego vs. callback listy: wynik sprawdzenia po naprawie dociąga wiersz
    // z aktualnej listy, a nie z migawki sprzed wielu sekund (lista mogła się w tym czasie odświeżyć).
    private readonly SemaphoreSlim _packRepairVerifySemaphore = new(1, 1);

    private ModPackRepairFlow GetModPackRepairFlow() =>
        _modPackRepairFlow ??= new ModPackRepairFlow(
            new CoreModPackRepairService(CreatePackRepairInstaller),
            _localizationService,
            (message, title, yes, no) => Dispatcher.UIThread.InvokeAsync(
                () => ShowConfirmDialogAsync(message, title, yes, no)),
            (title, message) => Dispatcher.UIThread.InvokeAsync(
                () => ShowMessageAsync(title, message)),
            CreateModManagerCallbacks);

    private ModPackInstaller CreatePackRepairInstaller() =>
        new(
            _configuration ?? App.GetService<Microsoft.Extensions.Configuration.IConfiguration>(),
            new ConfigService(),
            _dllModificationService,
            _diagnosticsOutput ?? new UIDiagnosticsOutput(_ => { }),
            App.GetService<ModInstanceInstaller>(),
            App.GetService<IModInstanceRepository>(),
            new SUSModder.Core.GameIntegration.EpicVersionManager(
                _diagnosticsOutput ?? new UIDiagnosticsOutput(_ => { }),
                new EpicUserInteractionAdapter(_userInteractionService)));

    private async Task CheckPackRepairStatesAsync()
    {
        if (PackInstances.Any(item => item.IsRepairing) ||
            !await _packRepairCheckSemaphore.WaitAsync(0))
            return;

        try
        {
            var candidates = PackInstances.Where(NeedsPackRepairCheck).ToList();
            foreach (var item in candidates)
            {
                if (item.IsBusy || item.IsRepairing)
                    continue;

                await CheckPackRepairItemAsync(item);
            }
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[PackRepair] Błąd sprawdzania: {ex.Message}");
        }
        finally
        {
            _packRepairCheckSemaphore.Release();
        }
    }

    // Sprawdzamy tylko zestawy z zapisanym kodem paczki: wstrzymany wpis ma origin stanu naprawy,
    // a zwykły wpis musi być zestawem użytkownika (nie katalogowym).
    private static bool NeedsPackRepairCheck(ModInstanceItem item) =>
        !string.IsNullOrWhiteSpace(item.Instance.SourcePackCode) &&
        (item.IsRepairPaused || ModInstanceOrigins.IsUserPack(item.Origin));

    private async Task CheckPackRepairItemAsync(ModInstanceItem item)
    {
        ModPack? pack;
        try
        {
            pack = await App.GetService<IModPackService>().GetPackAsync(item.Instance.SourcePackCode!);
        }
        catch
        {
            item.ApplyRepairCheck(new ModPackRepairCheckResult
            {
                InstanceId = item.InstanceId,
                ErrorCode = "mod_pack_repair_pack_unavailable",
                CanRepair = false
            });
            return;
        }

        await GetModPackRepairFlow().CheckAsync(item, pack);
    }

    private async Task RecheckSelectedPackInstanceAsync()
    {
        // Ten sam zestaw i ten sam wiersz, dla którego sprawdzenie pokazało wynik — bez podmiany celu.
        var item = SelectedPackInstance;
        if (item == null || !item.CanRecheckRepair || item.IsBusy || item.IsRepairActionRunning ||
            !await _packRepairVerifySemaphore.WaitAsync(0))
            return;

        item.IsRepairActionRunning = true;
        try
        {
            item.IsCheckingRepair = true;
            await CheckPackRepairItemAsync(item);
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[PackRepair] Błąd ponownego sprawdzenia: {ex.Message}");
        }
        finally
        {
            item.IsCheckingRepair = false;
            item.IsRepairActionRunning = false;
            _packRepairVerifySemaphore.Release();
        }
    }

    private async Task RepairSelectedPackInstanceAsync()
    {
        var item = SelectedPackInstance;
        if (item == null || item.IsRepairActionRunning || item.IsRepairing || !item.CanStartRepair)
        {
            // Przycisk jest aktywny także wtedy, gdy wynik sprawdzenia jest niepełny — nie kończymy w ciszy.
            if (item is { IsBusy: false, IsRepairActionRunning: false } && item.CanRecheckRepair)
                await RecheckSelectedPackInstanceAsync();
            return;
        }

        var outcome = new ModPackRepairFlowResult(
            new ModPackRepairOutcome(ModPackRepairOutcomeKind.Unavailable, "mod_pack_repair_failed"),
            item.SourcePackCode);
        // Blokada jest tylko na tym wpisie: naprawa innego zestawu ani jego aktualizacja nie czekają.
        // SUS-49 (review #106): ta sama rezerwacja zestawu co aktualizacja, uruchomienie, klon i usunięcie. Flagi
        // wiersza nie wystarczą: odświeżenie listy podmienia wiersz w trakcie operacji (nowy obiekt bez flag).
        // Odmowa = toast, bez kroku naprawy; wynik zostaje Unavailable bez kodu (bez drugiego komunikatu).
        var busy = await Operations.RunAsync(new ReservationOnlyTarget(PackOperationTarget.KeyFor(item.InstanceId)),
            new OperationOptions
            {
                OnBusy = () =>
                {
                    ToastService.ShowWarning(_localizationService.Get("ModPacks.PackOperationBusy"));
                    return Task.CompletedTask;
                }
            },
            async () =>
            {
                item.IsRepairActionRunning = true;
                try
                {
                    outcome = await GetModPackRepairFlow().RepairAsync(
                        item,
                        () => ReferenceEquals(SelectedPackInstance, item));
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"[PackRepair] Błąd akcji: {ex.Message}");
                    await Dispatcher.UIThread.InvokeAsync(() => ShowErrorDialogAsync(
                        ModPackRepairMessages.Error(_localizationService, "mod_pack_repair_failed"),
                        _localizationService.Get("UI.Packs.Repair.FailedTitle")));
                }
                finally
                {
                    item.IsRepairActionRunning = false;
                }
            }) == OperationOutcome.Busy;
        if (busy)
            return;

        if (outcome.Outcome is { Kind: ModPackRepairOutcomeKind.Unavailable, ErrorCode: not null } &&
            outcome.Outcome.ErrorCode != "mod_pack_repair_in_progress")
        {
            ToastService.ShowInfo(ModPackRepairMessages.Error(_localizationService, outcome.Outcome.ErrorCode));
        }

        await RefreshPackInstancesAsync();

        // Wykonany krok (stan zmieniony) zaznaczamy z powrotem, żeby drawera nie zamykać ani nie kończyć w ciszy.
        // Po odrzuceniu bez żadnej zmiany zaznaczenie zostaje tam, gdzie było.
        if (item.IsRepairing || item.IsCheckingRepair ||
            outcome.Outcome.Kind != ModPackRepairOutcomeKind.Declined)
        {
            SelectPackInstanceByPackCode(outcome.PackCode ?? item.SourcePackCode, item.InstanceId, outcome.InstanceId);
        }
    }

    /// <summary>
    /// Zaznacza wiersz tego samego zestawu po odświeżeniu. Naprawa tworzy wpis od nowa (nowe InstanceId),
    /// więc pierwszy klucz to ID wpisu zapisane przez Core (<paramref name="newInstanceId"/>), potem wiersz
    /// z aktualnej listy, dopiero na końcu kod paczki, gdy wskazuje dokładnie jeden wiersz. Nie zgadujemy.
    /// </summary>
    private void SelectPackInstanceByPackCode(string? packCode, string? liveInstanceId, string? newInstanceId = null)
    {
        if (string.IsNullOrWhiteSpace(packCode) && string.IsNullOrWhiteSpace(newInstanceId))
            return;

        static bool Selectable(ModInstanceItem candidate) =>
            !candidate.IsBusy && !candidate.IsRepairing &&
            !string.Equals(candidate.Origin, ModInstanceOrigins.RepairInProgress, StringComparison.Ordinal);

        // Kilka zestawów może mieć ten sam kod paczki. Z pominięciem starego wiersza bieżącego zestawu
        // zostaje tylko jeden kandydat; przy kilku zaznaczenie zostaje tam, gdzie było — nie zgadujemy.
        ModInstanceItem? Single(IEnumerable<ModInstanceItem> candidates)
        {
            var found = candidates
                .Where(candidate => !string.Equals(candidate.InstanceId, liveInstanceId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            return found.Count == 1 ? found[0] : null;
        }

        static bool SameEntry(ModInstanceItem candidate, ModInstanceItem liveRow) =>
            ReferenceEquals(candidate, liveRow) ||
            string.Equals(candidate.InstanceId, liveRow.InstanceId, StringComparison.OrdinalIgnoreCase);

        // Bieżący wiersz trzyma swój stan naprawy — zostaje, o ile nie jest wpisem wstrzymanym.
        var liveRow = string.IsNullOrWhiteSpace(liveInstanceId)
            ? null
            : PackInstances.FirstOrDefault(candidate =>
                string.Equals(candidate.InstanceId, liveInstanceId, StringComparison.OrdinalIgnoreCase));

        // Odświeżenie mogło już przynieść nowy wpis naprawionego zestawu (nowe InstanceId). Taki wiersz jest
        // jedynym kandydatem po odrzuceniu starego; dopiero bez niego zostaje bieżący wiersz (ma własny stan naprawy).
        // Stary wiersz sprzed odświeżenia (ten sam InstanceId, inny obiekt) nie jest nowym wpisem — pomijamy go.
        var renewedRow = Single(PackInstances.Where(candidate =>
            !string.IsNullOrWhiteSpace(packCode) &&
            string.Equals(candidate.SourcePackCode, packCode, StringComparison.OrdinalIgnoreCase) &&
            Selectable(candidate) &&
            (liveRow == null || !SameEntry(candidate, liveRow))));

        var live = (string.IsNullOrWhiteSpace(newInstanceId)
                ? null
                : PackInstances.FirstOrDefault(candidate =>
                    string.Equals(candidate.InstanceId, newInstanceId, StringComparison.OrdinalIgnoreCase)))
            ?? (liveRow != null && Selectable(liveRow) ? liveRow : null)
            ?? renewedRow;

        if (live == null || !Selectable(live))
            return;

        // Ustawiamy celowo także ten sam obiekt: przypinamy wiersz (session i skrót w zasobniku).
        SelectedPackInstance = live;
        _browserSession.For(ModBrowserTab.MyPacks).InstanceId = live.InstanceId;
    }
}