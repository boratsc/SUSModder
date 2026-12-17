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
    /// Instalacja gry dla naprawy Epic: wariant FULL dla Epic (<see cref="EpicModInstaller"/>) nie odtwarza plików gry,
    /// a gra pochodzi z legendary. Zdolność = wstrzyknięta fabryka managera naprawy; bez niej fail-closed.
    /// </summary>
    private bool EpicRepairVanillaPossible()
        => _repairEpicManagerFactory != null;

    /// <summary>
    /// Instaluje przypiętą grę do <paramref name="vanillaPath"/> na osobnej konfiguracji legendary (poza docelowym
    /// folderem). Sesja Epic użytkownika jest tylko czytana — przygotowanie przy uruchomieniu jej nie zmienia;
    /// prywatną konfigurację operacji (ACL, zero linków) tworzymy tuż przed install i kasujemy po niej. Gdy nie da się
    /// jej bezpiecznie utworzyć albo skasować, naprawa kończy się przed jakimkolwiek kopiowaniem i kasowaniem zestawu.
    /// </summary>
    /// <returns>true tylko przy pełnym sukcesie; LastEpicFailureCode niesie kod błędu.</returns>
    private async Task<bool> InstallRepairVanillaAsync(
        RepairPlan plan,
        string vanillaPath,
        Action<string>? seedIsolatedConfig,
        CancellationToken ct)
    {
        LastEpicFailureCode = null;
        var factory = _repairEpicManagerFactory;
        if (factory == null)
        {
            // Bez managera naprawy nie ma czego uruchamiać — stop przed tworzeniem stanu.
            LastEpicFailureCode = DownloadVerificationCodes.IsolatedSessionMissing;
            return false;
        }

        // Katalog wyjściowy instalacji gry musi być bezpieczny: bez linku w dowolnym poziomie i bez starej
        // instalacji w środku. Nie tworzymy tu żadnej kopii stagingu — to tylko brama przed uruchomieniem legendary.
        string? vanillaTargetError = CheckRepairVanillaTarget(vanillaPath);
        if (vanillaTargetError != null)
        {
            LastEpicFailureCode = vanillaTargetError;
            return false;
        }

        // Sprzątanie pozostałości po wcześniejszym crashu: tylko jednoznacznie własne katalogi, bez podążania za
        // linkami. Katalog z żywą blokadą (inna, równoległa naprawa) zostaje nietknięty, a cudza pozostałość z linkiem
        // jest tylko pomijana — sweeper nigdy nie usuwa obcych danych ani nie blokuje bieżącej naprawy.
        string? sweepError = SweepStaleIsolatedRepairConfigs();
        if (sweepError != null)
        {
            LastEpicFailureCode = sweepError;
            return false;
        }

        // Prywatny katalog operacji (ACL: bieżący użytkownik/SYSTEM/Administratorzy, zero linków) i trzymana blokada:
        // bez nich nie kopiujemy sesji, a równoległa naprawa nie jest kasowana przez sweep.
        var (operationRoot, operationLock) = CreateLockedRepairSessionRoot();
        if (operationRoot == null || operationLock == null)
        {
            // Przypadek częściowy: katalog powstał, ale blokady nie było — nie zostawiamy osieroconego folderu.
            if (operationRoot != null)
                RepairSessionCopyGuard.TryDeleteTree(operationRoot.FullName);
            LastEpicFailureCode = DownloadVerificationCodes.SafeDeleteUnavailable;
            return false;
        }

        // Blokada żyje przez całą pracę; zwalniamy ją tuż przed kasowaniem katalogu (pliku otwartego nie da się usunąć),
        // więc sweep w innym procesie widzi blokadę do samego końca pracy, a katalog znika zaraz po jej zwolnieniu.
        using (operationLock)
        {
            var isolatedConfig = operationRoot.FullName;
            try
            {
                var error = await PrepareIsolatedRepairConfigAsync(operationRoot, seedIsolatedConfig);
                if (error != null)
                {
                    LastEpicFailureCode = error;
                    return false;
                }

                // Manager naprawy odpowiada za katalog, na którym wykonuje operację; fabryka dostaje ten katalog jawnie.
                var manager = factory(_log, isolatedConfig, AppDomain.CurrentDomain.BaseDirectory);
                if (!PathsEqual(manager.LegendaryConfigDirectory, isolatedConfig))
                {
                    // Manager operujący na innej konfiguracji mógłby dotknąć instalacji użytkownika.
                    LastEpicFailureCode = DownloadVerificationCodes.IsolatedConfigMissing;
                    return false;
                }

                var installed = await manager.InstallIsolatedPinnedGameAsync(
                    AmongUsVersionHelper.NormalizeAmongVersion(plan.FullMod.AmongVersion), vanillaPath, isolatedConfig, ct);
                if (installed != true)
                {
                    LastEpicFailureCode = manager.LastFailureCode;
                    return false;
                }

                if (!File.Exists(EpicInstallPathResolver.GetExpectedGameExePath(vanillaPath)))
                {
                    // Poznany powód porażki managera (np. brak sesji) jest bliższy prawdy niż sama weryfikacja pliku.
                    LastEpicFailureCode ??= DownloadVerificationCodes.ManifestMissing;
                    return false;
                }

                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] Izolowana instalacja gry Epic nie powiodła się: {ex.GetType().Name} {ex.Message} AT {ex.StackTrace}");
                return false;
            }
            finally
            {
                // Zwalniamy blokadę przed kasowaniem: otwarty plik blokady uniemożliwiłby usunięcie katalogu.
                operationLock.Dispose();
                // Bez pewności co do braku linków katalog zostaje (lepiej pozostawić niż skasować cudze drzewo).
                if (!RepairSessionCopyGuard.TryDeleteNoFollow(isolatedConfig))
                    _log.Write("[ModPackInstaller] Prywatny katalog naprawy pozostał (brak pewności lub plik w użyciu); "
                               + "zostanie posprzątany przy następnej naprawie.");
            }
        }
    }

    /// <summary>
    /// Prywatny katalog operacji naprawy z żywą blokadą. Fail-closed: poza Windows, bez katalogu roboczego albo bez
    /// ACL/blokady zwraca <c>(null, null)</c>, a naprawa nie kopiuje sesji ani nie uruchamia legendary.
    /// </summary>
    private (DirectoryInfo? Root, FileStream? Lock) CreateLockedRepairSessionRoot()
        => RepairSessionCopyGuard.CreateLockedPrivateRoot(_repairTempDirectory ?? Path.GetTempPath());

    /// <summary>
    /// Katalog wyjściowy instalacji gry Epic: żaden poziom ścieżki nie może być linkiem, a istniejący katalog musi być
    /// pusty. Istniejąca zawartość = stara instalacja, której ta ścieżka nie nadpisuje (naprawa nie kopiuje starej gry).
    /// </summary>
    /// <returns>null gdy bezpiecznie, inaczej kod błędu.</returns>
    private static string? CheckRepairVanillaTarget(string vanillaPath)
    {
        // Dwukrotnie: link podsunięty tuż po pierwszej rundzie zostaje zauważony, zanim legendary dostanie ścieżkę.
        // shortcut: pełne zamknięcie wyścigu wymaga operacji na uchwytach (FILE_FLAG_OPEN_REPARSE_POINT).
        for (var pass = 0; pass < 2; pass++)
        {
            var error = CheckRepairVanillaTargetOnce(vanillaPath);
            if (error != null)
                return error;
        }

        return null;
    }

    private static string? CheckRepairVanillaTargetOnce(string vanillaPath)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vanillaPath));
            if (RepairSessionCopyGuard.IsReparsePoint(full))
                return DownloadVerificationCodes.SafeDeleteUnavailable;

            if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
                return "mod_pack_repair_vanilla_target_not_empty";

            return null;
        }
        catch (Exception)
        {
            return DownloadVerificationCodes.SafeDeleteUnavailable;
        }
    }

    /// <summary>
    /// Sprząta pozostałości po wcześniejszym crashu: wyłącznie katalogi o naszym prefiksie leżące bezpośrednio
    /// w katalogu roboczym naprawy. Katalog z żywą blokadą (równoległa naprawa) albo zawierający link w dowolnym
    /// poziomie jest POMIJANY (nie ruszamy cudzych danych), a nowa praca startuje obok we własnym katalogu. Sweep
    /// pełni rolę fail-safe: żaden pojedynczy problem nie blokuje bieżącej naprawy.
    /// </summary>
    /// <returns>null gdy możemy bezpiecznie kontynuować, inaczej kod błędu.</returns>
    private string? SweepStaleIsolatedRepairConfigs()
    {
        string workRoot;
        try
        {
            workRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_repairTempDirectory ?? Path.GetTempPath()));
            if (!Directory.Exists(workRoot))
                return null;
        }
        catch (Exception)
        {
            return null;
        }

        // Katalog roboczy jako link (np. przekierowany %TEMP%) nie pozwala jednoznacznie ustalić właściciela.
        if (RepairSessionCopyGuard.IsReparsePoint(workRoot))
            return null;

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(workRoot))
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
                if (!name.StartsWith(RepairSessionCopyGuard.RootPrefix, StringComparison.Ordinal))
                    continue;

                // Żywa blokada = trwająca naprawa w innym procesie: nie ruszamy jej katalogu.
                if (RepairSessionCopyGuard.IsActiveRepair(directory))
                {
                    _log.Write("[ModPackInstaller] Aktywna naprawa w katalogu tymczasowym — pomijam sprzątanie tej pozostałości.");
                    continue;
                }

                if (RepairSessionCopyGuard.HasAnyReparsePoint(directory))
                {
                    // Niepewne drzewo: zostawiamy (nie kasujemy cudzych danych pod połączoną ścieżką), ale nowa praca
                    // startuje w świeżym katalogu, więc nie blokujemy bieżącej naprawy.
                    _log.Write("[ModPackInstaller] Pozostałość naprawy zawiera link — pomijam ją.");
                    continue;
                }

                if (!RepairSessionCopyGuard.TryDeleteNoFollow(directory))
                {
                    // Zajęty plik/prześciowy cleanup: katalog zostaje do następnej naprawy, nowa praca startuje obok.
                    _log.Write("[ModPackInstaller] Nie udało się usunąć starej pozostałości naprawy — zostawiam ją.");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write("[ModPackInstaller] Błąd sprzątania pozostałości naprawy.");
        }

        return null;
    }

    /// <summary>
    /// Przygotowuje prywatną konfigurację operacji naprawy (poza konfiguracją użytkownika, bez korzenia wolumenu).
    /// Katalog ma ACL ustawiony przy utworzeniu; sesję i metadane gry kopiuje do niego manager (tylko odczyt konfiguracji
    /// użytkownika). Katalog bez prywatnego ACL lub kopia, której nie da się zweryfikować (link, błąd), zatrzymuje
    /// naprawę zanim cokolwiek zostanie skasowane.
    /// </summary>
    /// <returns>null gdy przygotowanie się powiodło, inaczej kod błędu.</returns>
    private async Task<string?> PrepareIsolatedRepairConfigAsync(DirectoryInfo operationRoot, Action<string>? seedIsolatedConfig)
    {
        var isolatedConfig = operationRoot.FullName;
        string userConfig;
        try
        {
            userConfig = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LegendaryBaseUrlState.ResolveConfigDirectory()));
        }
        catch (Exception)
        {
            return DownloadVerificationCodes.IsolatedConfigMissing;
        }

        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(isolatedConfig));
        if (string.Equals(target, userConfig, StringComparison.OrdinalIgnoreCase) ||
            IsSameOrChildPath(target, userConfig))
        {
            // Konfiguracja operacji nie może być ani leżeć wewnątrz konfiguracji użytkownika.
            _log.Write("[ModPackInstaller] Katalog operacji naprawy wskazuje konfigurację legendary użytkownika — przerywam.");
            return DownloadVerificationCodes.IsolatedConfigMissing;
        }

        // Wstrzyknięty katalog też nie może być konfiguracją użytkownika ani korzeniem wolumenu.
        if (_repairTempDirectory != null)
        {
            var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_repairTempDirectory));
            if (PathsEqual(temp, userConfig) || PathsEqual(temp, Path.GetPathRoot(Path.GetFullPath(_repairTempDirectory))))
            {
                _log.Write("[ModPackInstaller] Wstrzyknięty katalog tymczasowy naprawy jest niebezpieczny — przerywam.");
                return DownloadVerificationCodes.IsolatedConfigMissing;
            }
        }

        var boundaryError = ValidateSessionCopyBoundary(userConfig, target);
        if (boundaryError != null)
            return boundaryError;

        // Katalog operacji przygotowuje wołający z prywatnym ACL; bez tego potwierdzenia nie kopiujemy sesji.
        if (!RepairSessionCopyGuard.IsPrivateDirectory(isolatedConfig))
            return DownloadVerificationCodes.SafeDeleteUnavailable;

        seedIsolatedConfig?.Invoke(isolatedConfig);

        // Bez zewnętrznego seeda sesję i metadane kopiuje sam manager (tylko do odczytu) na prywatny katalog;
        // tu pilnujemy tylko, by po seedzie metadane gry były obecne (inaczej legendary nie pobierze buildów).
        if (seedIsolatedConfig != null &&
            !File.Exists(Path.Combine(isolatedConfig, "metadata", "963137e4c29d4c79a81323b8fab03a40.json")))
        {
            _log.Write("[ModPackInstaller] Brak przygotowanego stanu legendary dla naprawy Epic — przerywam.");
            return DownloadVerificationCodes.IsolatedConfigMissing;
        }

        return null;
    }

    /// <summary>
    /// Granica kopiowania: katalog operacji naprawy musi być rozłączny z konfiguracją użytkownika i nigdy nie może
    /// leżeć na jej ścieżce — sesja nigdy nie może trafić do konfiguracji użytkownika, a odczyt tylko stamtąd.
    /// </summary>
    /// <returns>null gdy granica jest zachowana, inaczej kod błędu.</returns>
    private static string? ValidateSessionCopyBoundary(string userConfig, string operationConfig)
    {
        if (string.IsNullOrWhiteSpace(userConfig) || string.IsNullOrWhiteSpace(operationConfig))
            return DownloadVerificationCodes.IsolatedSessionMissing;

        return IsSameOrChildPath(userConfig, operationConfig)
            ? DownloadVerificationCodes.IsolatedSessionMissing
            : null;
    }

    /// <summary>Dokłada przypiętą grę (poza plikami overlay) do katalogu nowej instancji Epic.</summary>
    private static string? CopyRepairVanillaIntoInstance(string installPath, string vanillaPath)
    {
        try
        {
            Directory.CreateDirectory(installPath);
            // Overlay zestawu (doorstop/winhttp/mods) już leży w folderze instancji - vanilla go nie nadpisuje.
            // Overlay to każdy plik gry, który powstał przy instalacji zestawu; plik gry z overlay już istnieje, więc
            // gra dopisuje tylko to, czego brakuje (np. Among Us.exe, Innersloth/*).
            CopyRepairContent(vanillaPath, installPath);
            return File.Exists(EpicInstallPathResolver.GetExpectedGameExePath(installPath))
                ? null
                : "mod_pack_repair_vanilla_missing";
        }
        catch (Exception)
        {
            return "mod_pack_repair_vanilla_missing";
        }
    }

    private static void CopyRepairContent(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(destDir, Path.GetFileName(file));
            // Plik już utworzony przez overlay (winhttp.dll, doorstop) zostaje - gra go nie zastępuje.
            if (File.Exists(dest))
                continue;
            File.Copy(file, dest, overwrite: false);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyRepairContent(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

}
