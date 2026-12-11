namespace SUSModder.Core.Utilities;

/// <summary>
/// Stable machine-readable failure codes for download/tool integrity checks.
/// UI maps these to localized strings; Core must not hardcode user-facing language for new failures.
/// </summary>
public static class DownloadVerificationCodes
{
    public const string HashMismatch = "download_hash_mismatch";
    public const string HashMissing = "download_hash_missing";
    public const string ToolHashMismatch = "tool_hash_mismatch";
    public const string ToolDownloadFailed = "tool_download_failed";
    public const string GameRegistered = "mod_pack_repair_vanilla_registered";

    /// <summary>
    /// Instalator policzył inny katalog docelowy niż ten, który zwalidowała i zbackupowała transakcja.
    /// Nic nie zostało usunięte; dane użytkownika są bezpieczne (SUS-20).
    /// </summary>
    public const string TargetMismatch = "mod_target_mismatch";

    /// <summary>
    /// Instalacja bez przygotowanej transakcji (puste wiązanie celu) trafiła na niepusty lub nieczytelny
    /// katalog docelowy. Nic nie zostało usunięte (SUS-27); pierwszy, pusty cel jest nadal dozwolony.
    /// </summary>
    public const string TargetUndeclared = "mod_target_undeclared";

    /// <summary>
    /// Izolowana konfiguracja legendary nie ma metadanych gry z adresami CDN — instalacja przypiętej wersji
    /// nie może pobrać buildów bez zmiany stanu konfiguracji użytkownika.
    /// </summary>
    public const string IsolatedConfigMissing = "mod_pack_repair_vanilla_config_missing";

    /// <summary>Izolowana konfiguracja nie ma potwierdzonej sesji Epic; bez interakcji użytkownika nie można jej utworzyć.</summary>
    public const string IsolatedSessionMissing = "mod_pack_repair_vanilla_auth_required";

    /// <summary>Brak bezpiecznego sposobu na atomową wymianę katalogu bez wyścigu z junctionem.</summary>
    public const string SafeDeleteUnavailable = "mod_pack_repair_safe_delete_unavailable";

    /// <summary>Nie udało się przygotować manifestu gry przypiętej wersji dla izolowanej instalacji.</summary>
    public const string ManifestMissing = "mod_pack_repair_vanilla_manifest_missing";
    public const string ArtifactVerificationFailed = "artifact_verification_failed";
}
