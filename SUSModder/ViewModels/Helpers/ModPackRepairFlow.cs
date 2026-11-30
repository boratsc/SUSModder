using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;

namespace SUSModder.ViewModels.Helpers;

internal interface IModPackRepairService
{
    Task<ModPackRepairCheckResult> CheckAsync(
        string instanceId,
        ModPack pack,
        CancellationToken ct = default);

    Task<ModPackInstallResult> RepairAsync(
        string instanceId,
        ModPack pack,
        string checkToken,
        bool userConsented,
        IProgress<(int percent, string message)>? progress = null,
        ModManagerUserCallbacks? callbacks = null,
        CancellationToken ct = default);
}

internal sealed class CoreModPackRepairService : IModPackRepairService
{
    private readonly Func<ModPackInstaller> _installerFactory;

    public CoreModPackRepairService(Func<ModPackInstaller> installerFactory)
    {
        _installerFactory = installerFactory;
    }

    public Task<ModPackRepairCheckResult> CheckAsync(
        string instanceId,
        ModPack pack,
        CancellationToken ct = default) =>
        _installerFactory().CheckRepairAsync(instanceId, pack, ct);

    public Task<ModPackInstallResult> RepairAsync(
        string instanceId,
        ModPack pack,
        string checkToken,
        bool userConsented,
        IProgress<(int percent, string message)>? progress = null,
        ModManagerUserCallbacks? callbacks = null,
        CancellationToken ct = default) =>
        _installerFactory().RepairAsync(
            instanceId,
            pack,
            checkToken,
            userConsented,
            progress,
            callbacks,
            ct);
}

internal enum ModPackRepairOutcomeKind
{
    Success,
    Declined,
    Unavailable,
    Failed
}

internal sealed record ModPackRepairOutcome(
    ModPackRepairOutcomeKind Kind,
    string? ErrorCode = null,
    ModPackRepairCheckResult? Check = null);

/// <summary>
/// Wynik naprawy wraz z kodem paczki, której dotyczyła. Naprawa tworzy wpis od nowa (nowe InstanceId),
/// więc UI odszukuje zestaw po ID wpisu zapisanym przez Core (albo po kodzie paczki, gdy Core go nie podało).
/// </summary>
internal sealed record ModPackRepairFlowResult(
    ModPackRepairOutcome Outcome,
    string? PackCode,
    string? InstanceId = null)
{
    public static implicit operator ModPackRepairFlowResult(ModPackRepairOutcome outcome) => new(outcome, null);
}

internal sealed class ModPackRepairFlow
{
    private const string CheckFailedCode = "mod_pack_repair_check_failed";
    private const string RecheckFailedCode = "mod_pack_repair_recheck_failed";
    private const string IncompleteCode = "mod_pack_repair_incomplete";

    private readonly IModPackRepairService _service;
    private readonly ILocalizationService _localization;
    private readonly Func<string, string, string?, string?, Task<bool>> _confirm;
    private readonly Func<string, string, Task> _showMessage;
    private readonly Func<ModManagerUserCallbacks>? _callbacks;
    private readonly ConcurrentDictionary<string, byte> _checking = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckedRepair> _checks = new(StringComparer.OrdinalIgnoreCase);
    private int _repairRunning;
    private bool _repairStarted;

    /// <summary>
    /// Prawda od pierwszego kliknięcia „Napraw/Ponów naprawę" do końca naprawy (nie od pierwszego postępu).
    /// Lista nie może wtedy podmienić wiersza, który trzyma stan naprawy.
    /// </summary>
    public bool IsRepairStarted => Volatile.Read(ref _repairStarted);

    public ModPackRepairFlow(
        IModPackRepairService service,
        ILocalizationService localization,
        Func<string, string, string?, string?, Task<bool>> confirm,
        Func<string, string, Task> showMessage,
        Func<ModManagerUserCallbacks>? callbacks = null)
    {
        _service = service;
        _localization = localization;
        _confirm = confirm;
        _showMessage = showMessage;
        _callbacks = callbacks;
    }

    public async Task CheckAsync(
        ModInstanceItem item,
        ModPack? pack,
        CancellationToken ct = default)
    {
        if (item.IsBusy || item.IsRepairing || Volatile.Read(ref _repairRunning) != 0 ||
            !_checking.TryAdd(item.InstanceId, 0))
            return;

        item.IsCheckingRepair = true;
        try
        {
            var check = pack == null
                ? ErrorCheck(item.InstanceId, "mod_pack_repair_pack_required")
                : await CheckCoreAsync(item.InstanceId, pack, ct);
            ApplyCheck(item, pack, check);
        }
        finally
        {
            item.IsCheckingRepair = false;
            _checking.TryRemove(item.InstanceId, out _);
        }
    }

    public async Task<ModPackRepairFlowResult> RepairAsync(
        ModInstanceItem item,
        Func<bool> isCurrent,
        CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _repairRunning, 1, 0) != 0)
            return new ModPackRepairOutcome(ModPackRepairOutcomeKind.Unavailable, "mod_pack_repair_in_progress");

        var ownsBusyState = false;
        try
        {
            if (item.IsBusy || item.IsCheckingRepair ||
                !_checks.TryGetValue(item.InstanceId, out var checkedRepair) ||
                !ReferenceEquals(checkedRepair.Item, item) ||
                checkedRepair.Pack == null)
                return new ModPackRepairOutcome(ModPackRepairOutcomeKind.Unavailable, "mod_pack_repair_check_required");

            var check = checkedRepair.Check;
            if (!check.NeedsRepair || !check.CanRepair || string.IsNullOrWhiteSpace(check.CheckToken))
                return new ModPackRepairOutcome(
                    ModPackRepairOutcomeKind.Unavailable,
                    check.ErrorCode ?? "mod_pack_repair_unavailable",
                    check);

            var confirmed = await _confirm(
                ModPackRepairMessages.Confirmation(_localization, check),
                _localization.Get("UI.Packs.Repair.RequiredTitle"),
                _localization.Get("UI.Packs.Repair.ConfirmButton"),
                _localization.Get("UI.Buttons.Cancel"));
            if (!confirmed)
                return new ModPackRepairFlowResult(
                    new ModPackRepairOutcome(ModPackRepairOutcomeKind.Declined, Check: check),
                    checkedRepair.Pack.PackCode);

            if (!isCurrent() || !IsSameCheck(item, checkedRepair))
                return await FailAsync(item, checkedRepair.Pack, "mod_pack_repair_target_changed", ct);

            var packCode = string.IsNullOrWhiteSpace(checkedRepair.Pack.PackCode)
                ? item.SourcePackCode
                : checkedRepair.Pack.PackCode;

            item.IsRepairing = true;
            item.IsBusy = true;
            ownsBusyState = true;
            // Naprawa usuwa stare pliki, a nowy wpis dostaje nowe InstanceId: zestaw nie jest uruchamialny,
            // dopóki sprawdzenie nie potwierdzi wyniku (także gdy listę odświeży inne zdarzenie w trakcie).
            item.IsRepairPaused = true;
            item.Progress = 0;
            item.StatusMessage = _localization.Get("UI.Packs.Repair.Progress");
            // Wiersz ma już stan naprawy: od teraz lista nie może go podmienić (nowe ID z odświeżenia).
            Volatile.Write(ref _repairStarted, true);

            var progress = new Progress<(int percent, string message)>(value =>
            {
                item.Progress = Math.Clamp(value.percent, 0, 100);
                item.StatusMessage = _localization.Get("UI.Packs.Repair.Progress");
            });

            ModPackInstallResult result;
            try
            {
                result = await _service.RepairAsync(
                    item.InstanceId,
                    checkedRepair.Pack,
                    check.CheckToken,
                    userConsented: true,
                    progress,
                    _callbacks?.Invoke(),
                    ct);
            }
            catch
            {
                result = new ModPackInstallResult
                {
                    Success = false,
                    InstanceId = item.InstanceId,
                    ErrorMessage = "mod_pack_repair_failed"
                };
            }

            // Sukces Core oznacza nowy wpis (nowe InstanceId) — ponowne sprawdzenie musi pytać o niego,
            // nie o usunięty stary instalacji.
            var recheckTargetId = string.IsNullOrWhiteSpace(result.InstanceId)
                ? item.InstanceId
                : result.InstanceId;
            // Wpis, który zapisała naprawa, a nie da się go sprawdzić: to nie znaczy, że stary wpis dalej jest uszkodzony.
            var createdEntryMissing = result.Success && !string.IsNullOrEmpty(result.InstanceId) &&
                !string.Equals(result.InstanceId, item.InstanceId, StringComparison.OrdinalIgnoreCase);
            var recheck = await CheckCoreAsync(recheckTargetId, checkedRepair.Pack, CancellationToken.None);
            ApplyCheck(item, checkedRepair.Pack, recheck);

            string? errorCode;
            if (!result.Success || result.IsPartial || !string.IsNullOrWhiteSpace(result.ErrorMessage))
                errorCode = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? IncompleteCode
                    : result.ErrorMessage;
            else if (!string.IsNullOrEmpty(recheck.ErrorCode))
                errorCode = !createdEntryMissing && recheck.ErrorCode == CheckFailedCode
                    ? RecheckFailedCode
                    : recheck.ErrorCode;
            else if (recheck.NeedsRepair)
                errorCode = IncompleteCode;
            else
                errorCode = null;

            if (errorCode != null)
                return new ModPackRepairFlowResult(
                    await FailAsync(item, checkedRepair.Pack, errorCode, CancellationToken.None, recheck),
                    packCode);

            item.MarkRepairVerified();
            await _showMessage(
                _localization.Get("UI.Packs.Repair.SuccessTitle"),
                _localization.Get("UI.Packs.Repair.Success"));
            return new ModPackRepairFlowResult(
                new ModPackRepairOutcome(ModPackRepairOutcomeKind.Success, Check: recheck),
                packCode,
                createdEntryMissing ? null : result.InstanceId);
        }
        finally
        {
            if (ownsBusyState)
            {
                item.IsRepairing = false;
                item.IsBusy = false;
                item.Progress = 0;
                item.StatusMessage = string.Empty;
            }
            Volatile.Write(ref _repairRunning, 0);
            Volatile.Write(ref _repairStarted, false);
        }
    }

    private async Task<ModPackRepairOutcome> FailAsync(
        ModInstanceItem item,
        ModPack pack,
        string errorCode,
        CancellationToken ct,
        ModPackRepairCheckResult? check = null)
    {
        var latestCheck = check ?? await CheckCoreAsync(item.InstanceId, pack, ct);
        ApplyCheck(item, pack, latestCheck);
        await _showMessage(
            _localization.Get("UI.Packs.Repair.FailedTitle"),
            ModPackRepairMessages.Error(_localization, errorCode));
        return new ModPackRepairOutcome(ModPackRepairOutcomeKind.Failed, errorCode, latestCheck);
    }

    private async Task<ModPackRepairCheckResult> CheckCoreAsync(
        string instanceId,
        ModPack pack,
        CancellationToken ct)
    {
        try
        {
            return await _service.CheckAsync(instanceId, pack, ct)
                   ?? ErrorCheck(instanceId, CheckFailedCode);
        }
        catch
        {
            return ErrorCheck(instanceId, CheckFailedCode);
        }
    }

    private void ApplyCheck(ModInstanceItem item, ModPack? pack, ModPackRepairCheckResult check)
    {
        _checks[item.InstanceId] = new CheckedRepair(item, pack, check);
        item.ApplyRepairCheck(check);
    }

    private bool IsSameCheck(ModInstanceItem item, CheckedRepair expected) =>
        _checks.TryGetValue(item.InstanceId, out var current) &&
        ReferenceEquals(current, expected);

    private static ModPackRepairCheckResult ErrorCheck(string instanceId, string errorCode) =>
        new()
        {
            InstanceId = instanceId,
            ErrorCode = errorCode,
            CanRepair = false
        };

    private sealed record CheckedRepair(
        ModInstanceItem Item,
        ModPack? Pack,
        ModPackRepairCheckResult Check);
}
