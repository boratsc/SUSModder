using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;

namespace SUSModder.ViewModels.Helpers;

internal static class ModPackRepairMessages
{
    public static string ErrorKey(string? errorCode) => errorCode switch
    {
        "mod_instance_not_found" => "UI.Packs.InstanceNotFound",
        "mod_instance_installer_unavailable" => "UI.Packs.InstallerUnavailable",
        "mod_pack_repair_platform_unsupported" => "UI.Packs.Repair.Errors.PlatformUnsupported",
        "mod_pack_repair_external_dll_too_large" or
        "mod_pack_repair_external_dll_size_mismatch" => "UI.Packs.Repair.Errors.DllDownloadDamaged",
        "mod_pack_repair_full_version_unknown" => "UI.Packs.Repair.Errors.FullVersionUnknown",
        "mod_pack_repair_installed_version_unknown" => "UI.Packs.Repair.Errors.InstalledVersionUnknown",
        "mod_pack_full_mod_among_version_unresolved" => "UI.Packs.Repair.Errors.VersionUnknown",
        // Wersja gry zapisana w zestawie jest nieczytelna: naprawa nie ruszyła, więc nie straszymy zmianą plików.
        "custom_full_among_version_missing" => "UI.Packs.Repair.Errors.PackGameVersionInvalid",
        "mod_pack_repair_pack_unavailable" => "UI.Packs.Repair.Errors.PackUnavailable",
        "mod_pack_repair_pack_required" or
        "mod_pack_repair_pack_mismatch" or
        "mod_pack_repair_full_version_changed" or
        "mod_pack_missing_full_mod" or
        "mod_pack_full_mod_not_in_catalog" => "UI.Packs.Repair.Errors.PackChanged",
        "mod_pack_repair_pack_blocked" or
        "mod_pack_repair_external_dll_not_clean" => "UI.Packs.Repair.Errors.PackBlocked",
        "mod_pack_repair_full_download_missing" or
        "mod_pack_repair_external_dll_download_missing" or
        "custom_full_download_missing" => "UI.Packs.Repair.Errors.DownloadMissing",
        "mod_pack_repair_map_missing" or
        "mod_pack_repair_map_mismatch" or
        "mod_pack_repair_map_version_mismatch" or
        "mod_pack_repair_state_mismatch" or
        "mod_pack_repair_target_missing" => "UI.Packs.Repair.Errors.InstallationChanged",
        // Nieczytelna mapa (uszkodzony plik) to inny przypadek niż „mapy nie ma": nie zgadujemy, czyj to folder.
        "mod_pack_repair_map_unreadable" => "UI.Packs.Repair.Errors.MapUnreadable",
        "mod_pack_repair_unsafe_path" or
        "mod_pack_repair_path_is_link" or
        "mod_pack_repair_path_unreadable" or
        "mod_pack_repair_unsafe_dll_path" => "UI.Packs.Repair.Errors.FolderUnsafe",
        "mod_pack_repair_duplicate_dll" or
        "mod_pack_repair_duplicate_dll_target" => "UI.Packs.Repair.Errors.DuplicateDll",
        "mod_pack_repair_dll_version_unknown" or
        "mod_pack_repair_dll_not_in_catalog" or
        "mod_pack_repair_dll_unavailable" => "UI.Packs.Repair.Errors.DllUnavailable",
        "mod_pack_repair_external_dll_hash_missing" or
        "mod_pack_repair_external_dll_hash_mismatch" => "UI.Packs.Repair.Errors.DllDamaged",
        "mod_pack_repair_consent_required" or
        "mod_pack_repair_check_required" => "UI.Packs.Repair.Errors.ConsentRequired",
        "mod_pack_repair_safe_delete_unavailable" => "UI.Packs.Repair.Errors.SafeDeleteUnavailable",
        "mod_pack_repair_vanilla_auth_required" => "UI.Packs.Repair.Errors.EpicLoginRequired",
        // Epic: brak gotowej konfiguracji pobierania (osobny powód niż brak sesji).
        "mod_pack_repair_vanilla_config_missing" => "UI.Packs.Repair.Errors.EpicSetupMissing",
        // Epic: gra się zainstalowała, ale brakuje jej pliku uruchamiania (np. przerwane pobieranie).
        "mod_pack_repair_vanilla_manifest_missing" => "UI.Packs.Repair.Errors.EpicDownloadMissing",
        // Neutralnie: naprawa nie ruszyła, więc nie dokładamy ogólnego „pliki mogły zostać zmienione".
        "mod_pack_repair_epic_vanilla_unavailable" => "UI.Packs.Repair.Errors.EpicGameOnly",
        // Brama przed instalacją gry: w katalogu docelowym leżą już pliki, więc naprawa się nie zaczęła.
        "mod_pack_repair_vanilla_target_not_empty" => "UI.Packs.Repair.Errors.VanillaTargetNotEmpty",
        "mod_pack_repair_in_progress" => "UI.Packs.Repair.Errors.InProgress",
        "mod_pack_repair_target_changed" => "UI.Packs.Repair.Errors.TargetChanged",
        "mod_pack_repair_cancelled" => "UI.Packs.Repair.Errors.Cancelled",
        "mod_pack_repair_check_failed" => "UI.Packs.Repair.Errors.CheckFailed",
        "mod_pack_repair_recheck_failed" => "UI.Packs.Repair.Errors.RecheckFailed",
        "mod_pack_repair_incomplete" => "UI.Packs.Repair.Errors.Incomplete",
        "mod_pack_repair_staged_version_mismatch" => "UI.Packs.Repair.Errors.InstalledVersionMismatch",
        "mod_pack_repair_failed" or
        "mod_pack_repair_staged_dll_path_mismatch" or
        "mod_pack_repair_external_dll_failed" or
        "mod_pack_repair_commit_failed" or
        "mod_pack_repair_vanilla_missing" or
        "mod_pack_repair_vanilla_registered" or
        "mod_pack_repair_dll_missing" or
        "mod_pack_repair_state_cleanup_failed" or
        "mod_pack_repair_unavailable" => "UI.Packs.Repair.Errors.Failed",
        _ => "UI.Packs.Repair.Errors.Unknown"
    };

    public static string Error(ILocalizationService localization, string? errorCode) =>
        localization.Get(ErrorKey(errorCode));

    public static string Required(ILocalizationService localization, ModPackRepairCheckResult check)
    {
        var unknown = localization.Get("UI.Inspector.CompatNotChecked");
        return localization.GetFormatted(
            "UI.Packs.Repair.Required",
            string.IsNullOrWhiteSpace(check.InstalledAmongVersion) ? unknown : check.InstalledAmongVersion,
            string.IsNullOrWhiteSpace(check.RequiredAmongVersion) ? unknown : check.RequiredAmongVersion);
    }

    public static string Confirmation(ILocalizationService localization, ModPackRepairCheckResult check) =>
        localization.GetFormatted("UI.Packs.Repair.ConfirmMessage", Required(localization, check));
}
