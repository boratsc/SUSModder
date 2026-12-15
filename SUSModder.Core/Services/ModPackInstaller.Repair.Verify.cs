using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Storage;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services;

public sealed partial class ModPackInstaller
{
    /// <summary>
    /// Ziel naprawy = katalog instancji, który wolno usunąć istniejącym mechanizmem odinstalowania:
    /// ściśle pod biblioteką modów, bez reparse pointów i z mapą należącą do tej instancji.
    /// </summary>
    private async Task<RepairTarget> ValidateRepairTargetAsync(
        ModInstance instance,
        Action<string>? mapError = null,
        CancellationToken ct = default)
    {
        RepairTarget Fail(string code)
        {
            mapError?.Invoke(code);
            return new RepairTarget { ErrorCode = code };
        }

        var rootValidation = ModsInstallPathGuard.Validate(PathSettings.ModsInstallPath, probeWriteAccess: false);
        if (!rootValidation.IsValid)
            return Fail("mod_pack_repair_unsafe_path");

        string root;
        string installPath;
        try
        {
            if (!Path.IsPathRooted(instance.InstallPath))
                return Fail("mod_pack_repair_unsafe_path");
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootValidation.Message));
            installPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.InstallPath));
        }
        catch
        {
            return Fail("mod_pack_repair_unsafe_path");
        }

        if (string.Equals(root, installPath, StringComparison.OrdinalIgnoreCase) ||
            !IsSameOrChildPath(installPath, root) ||
            StorageLinkBoundary.IsLinkPath(root, root, out _) ||
            StorageLinkBoundary.IsLinkPath(installPath, root, out _))
        {
            return Fail("mod_pack_repair_unsafe_path");
        }

        if (File.Exists(installPath) && !Directory.Exists(installPath))
            return Fail("mod_pack_repair_unsafe_path");

        if (!Directory.Exists(installPath))
            return new RepairTarget { InstallPath = installPath };

        // Istniejący folder musi mieć czytelną mapę z InstanceId tego wpisu. Brak mapy, puste InstanceId albo plik
        // nieczytelny = nie wiemy, czyj to folder, więc go nie usuwamy (kod mówi o tym wprost).
        var mapPath = Path.Combine(installPath, ".susmodder-install.json");
        if (StorageLinkBoundary.IsLinkPath(mapPath, root, out _))
            return Fail("mod_pack_repair_path_is_link");

        if (CheckRepairTreeHasNoLinks(installPath) != null)
            return Fail("mod_pack_repair_path_is_link");

        InstallationMap? map;
        try
        {
            map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write($"[ModPackInstaller] Nieczytelna mapa instalacji naprawy: {ex.Message}");
            return Fail("mod_pack_repair_map_unreadable");
        }

        // LoadInstallationMapAsync zwraca null również dla uszkodzonego pliku — brak lub pusty InstanceId = nie nasz folder.
        if (map == null)
            return Fail(File.Exists(mapPath) ? "mod_pack_repair_map_unreadable" : "mod_pack_repair_map_missing");
        if (!MapOwnedBy(map, instance.InstanceId))
            return Fail(string.IsNullOrWhiteSpace(map.InstanceId)
                ? "mod_pack_repair_map_missing"
                : "mod_pack_repair_map_mismatch");

        ct.ThrowIfCancellationRequested();
        return new RepairTarget { InstallPath = installPath };
    }

    /// <summary>
    /// Wersja gry wymagana przez zestaw — z paczki, nie z tego, co zapisał mod główny. Inaczej porównanie
    /// „po instalacji" mierzyłoby zapis zamiast manifestu i po poprawnym ponowieniu gasiło fałszywym błędem.
    /// Zestaw z własnym modem głównym: surowa wartość artefaktu, potem metadata paczki — bez normalizacji.
    /// </summary>
    private static ModConfiguration? WithExactGameVersion(
        ModConfiguration fullConfig,
        ModPack pack,
        bool bypassTrimmedMetadata)
    {
        if (!pack.HasCustomFullMod)
            return fullConfig;

        // Naprawa nie ufa kopii z metadata: parse wypełnia nią artefakt przyciętą wartością, co ukryłoby odstającą
        // spację. Surową wartość bierzemy z artefaktu tylko, gdy przysłał ją sam API; w przeciwnym razie z Metadata.
        string? raw;
        if (pack.CustomFullMod!.AmongVersionFromMetadata || string.IsNullOrWhiteSpace(pack.CustomFullMod.AmongVersion))
            raw = TryReadRawAmongVersionFromMetadata(pack.Metadata, bypassTrimmedMetadata, out var fromMeta) ? fromMeta : null;
        else
            raw = pack.CustomFullMod.AmongVersion;
        // Naprawa: wybrane SUROWE źródło (artefakt albo metadata bez Trim) musi być dokładną datą. Przycięty odczyt
        // metadata nie może ukryć odstającej spacji, a artefakt z wadliwą wartością nie może ustąpić poprawnej metadata.
        if (bypassTrimmedMetadata && !string.IsNullOrWhiteSpace(raw) && !IsExactGameVersion(raw))
            return null;
        fullConfig.AmongVersion = raw ?? string.Empty;
        return fullConfig;
    }

    /// <summary>
    /// Naprawa zestawu z własnym modem głównym: buduje config z SUROWĄ wersją gry (artefakt, potem metadata bez Trim).
    /// Odczyt metadata przycinający spacje (<see cref="ModPackService.TryReadAmongVersionFromMetadata"/>) nie może
    /// ukryć odstającej wartości, bo nazwa manifestu Epic pochodzi właśnie stąd. Wartość jest potem walidowana surowo.
    /// </summary>
    internal static bool TryBuildCustomFullModConfigStrictRaw(
        ModPack pack,
        ModPackCustomArtifact customFull,
        out ModConfiguration? config,
        out string? errorMessage)
    {
        if (!TryBuildCustomFullModConfig(pack, customFull, out config, out errorMessage))
            return false;

        var strict = WithExactGameVersion(config!, pack, bypassTrimmedMetadata: true);
        if (strict == null)
        {
            // Fail-closed: nie zostawiajmy przyciętego configu z pierwszego kroku, bo wywołujący mógłby go użyć.
            config = null;
            return false;
        }

        config!.AmongVersion = strict.AmongVersion;
        return true;
    }

    /// <summary>
    /// Surowa AmongVersion z metadata paczki (<c>amongVersion</c> / <c>among_version</c>). Domyślnie tak jak odczyt
    /// produkcyjny (po Trim); <paramref name="raw"/> zwraca wartość bez przycinania, żeby naprawa mogła odrzucić
    /// odstające spacje zamiast je ukryć.
    /// </summary>
    private static bool TryReadRawAmongVersionFromMetadata(JsonElement? metadata, bool raw, out string amongVersion)
    {
        if (!raw)
            return ModPackService.TryReadAmongVersionFromMetadata(metadata, out amongVersion);

        amongVersion = string.Empty;
        if (metadata is not { ValueKind: JsonValueKind.Object } meta)
            return false;

        foreach (var name in new[] { "amongVersion", "among_version" })
        {
            if (!meta.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
                continue;
            var value = prop.GetString();
            if (string.IsNullOrWhiteSpace(value))
                return false;
            amongVersion = value!;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Wszystkie DLL manifestu muszą dać się zainstalować do nowej instancji: katalogowe istnieją w katalogu
    /// z dokładną wersją, external są czyste, mają hash i bezpieczną ścieżkę. Nic tu nie instalujemy.
    /// </summary>
    private string? ValidateRepairDlls(
        ModInstance instance,
        ModPack pack,
        IReadOnlyList<ModConfiguration> catalog)
    {
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catalogIds = new HashSet<int>();
        var installPath = Path.GetFullPath(instance.InstallPath);
        var gamePath = ResolveRepairGamePath(installPath, instance.Platform);
        foreach (var entry in pack.DllMods)
        {
            if (!catalogIds.Add(entry.DllModId))
                return "mod_pack_repair_duplicate_dll";
            if (IsLatestVersion(entry.DllModVersion))
                return "mod_pack_repair_dll_version_unknown";

            var match = catalog.FirstOrDefault(c => c.Id == entry.DllModId);
            if (match == null || !string.Equals(match.ModType, "dll", StringComparison.OrdinalIgnoreCase))
                return "mod_pack_repair_dll_not_in_catalog";
            var fileName = ModDownloadUrlBuilder.GetDllFileName(CloneForInstall(match, entry.DllModVersion), instance.Platform);
            if (!TryResolveSafeDllDirectory(gamePath, match.DllInstallPath, out var directory) ||
                !TryResolveSafeDllPath(directory, fileName, out var path) ||
                !destinations.Add(path))
            {
                return "mod_pack_repair_unsafe_dll_path";
            }
        }

        foreach (var external in EnumerateExternalDlls(pack))
        {
            if (!string.Equals(external.VtStatus, "clean", StringComparison.OrdinalIgnoreCase))
                return "mod_pack_repair_external_dll_not_clean";
            if (!Sha256Verifier.IsWellFormedHash(external.Sha256))
                return "mod_pack_repair_external_dll_hash_missing";
            if (!IsHttpDownloadUrl(GetExternalDllDownloadUrl(pack.PackCode, external)))
                return "mod_pack_repair_external_dll_download_missing";
            if (!TryResolveSafeDllDirectory(gamePath, external.DllInstallPath, out var directory) ||
                !TryResolveSafeDllPath(directory, external.FileName, out var path) ||
                !destinations.Add(path))
            {
                return "mod_pack_repair_unsafe_dll_path";
            }
        }

        return null;
    }

    private static bool MapOwnedBy(InstallationMap? map, string instanceId)
        => map != null &&
           !string.IsNullOrWhiteSpace(map.InstanceId) &&
           string.Equals(map.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase);

    private static string ResolveRepairGamePath(string installPath, string platform)
    {
        if (!string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase))
            return installPath;

        var trimmed = Path.TrimEndingDirectorySeparator(installPath);
        return string.Equals(Path.GetFileName(trimmed), "AmongUs", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, "AmongUs");
    }

    /// <summary>
    /// Potwierdza rzeczywistą wersję gry tym samym readerem co Vanilla: globalgamemanagers, potem EXE.
    /// Brak czytelnej wersji nie jest sukcesem weryfikacji i blokuje finalizację naprawy.
    /// </summary>
    private string? VerifyRepairGameVersion(RepairPlan plan, ModInstance installed)
    {
        var required = AmongUsVersionHelper.NormalizeAmongVersion(plan.FullMod.AmongVersion);
        var gamePath = ResolveRepairGamePath(installed.InstallPath, installed.Platform);
        var actual = AmongUsVersionHelper.NormalizeAmongVersion(GameLocator.GetGameVersion(gamePath));
        if (string.IsNullOrWhiteSpace(actual) || string.Equals(actual, "Nieznana", StringComparison.OrdinalIgnoreCase))
        {
            _log.Write("[ModPackInstaller] Nie udało się odczytać wersji gry po naprawie — wynik nie jest zweryfikowany.");
            return "mod_pack_repair_installed_version_unknown";
        }

        if (!string.Equals(actual, required, StringComparison.OrdinalIgnoreCase))
        {
            _log.Write($"[ModPackInstaller] Wersja gry po naprawie '{actual}' nie zgadza się z wymaganą '{required}'.");
            return "mod_pack_repair_staged_version_mismatch";
        }

        _log.Write($"[ModPackInstaller] Wersja gry po naprawie potwierdzona: {actual}.");
        return null;
    }

    private static string? CheckRepairTreeHasNoLinks(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return null;

            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    if (FileSystemUtilities.IsReparsePoint(entry))
                        return "mod_pack_repair_path_is_link";
                    var entryAttributes = File.GetAttributes(entry);
                    if (entryAttributes.HasFlag(FileAttributes.Directory))
                        pending.Push(entry);
                }
            }
            return null;
        }
        catch
        {
            return "mod_pack_repair_path_unreadable";
        }
    }

    /// <summary>Porównanie ścieżek — deleguje do jedynej implementacji <see cref="InstallTargetBinding.Matches"/> (fail closed).</summary>
    private static bool PathsEqual(string? left, string? right)
        => !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
           InstallTargetBinding.Matches(left!, right);

    private static bool IsHttpDownloadUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static string ComputeCheckToken(
        string instanceId,
        string installPath,
        string packCode,
        string fullVersion,
        string installedAmong,
        string requiredAmong,
        string manifestFingerprint)
    {
        return ComputeFingerprint(new
        {
            instanceId,
            installPath,
            packCode,
            fullVersion,
            installedAmong,
            requiredAmong,
            manifestFingerprint
        });
    }

    private static string ComputeFingerprint(object value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();

    private string GetExternalDllDownloadUrl(string packCode, ModPackExternalDll external)
    {
        if (!string.IsNullOrWhiteSpace(external.DownloadUrl))
            return external.DownloadUrl;
        return $"{_apiV2BaseUrl}/modpacks/{Uri.EscapeDataString(packCode)}/dlls/{Uri.EscapeDataString(external.Sha256)}";
    }

}
