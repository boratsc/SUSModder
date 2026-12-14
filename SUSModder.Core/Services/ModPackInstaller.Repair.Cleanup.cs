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
    /// Pliki uszkodzonego zestawu: tylko gdy mapa instalacji potwierdza, że folder należy do tego wpisu.
    /// Brak mapy, inny właściciel, link albo nieczytelna mapa = plików nie ruszamy. Wyjątek dotyczy folderu
    /// wyczyszczonego przez ten plan tuż przed instalacją: brak mapy po awarii instalatora albo częściowa mapa
    /// po wyjątku jej zapisu, z ID tej próby nawet gdy częściowy JSON nie zawiera jeszcze właściciela.
    /// Poprawna mapa innego właściciela zawsze blokuje.
    /// </summary>
    private async Task<bool> TryDeleteRepairFilesAsync(
        ModInstance instance,
        string root,
        bool allowMissingMap = false,
        bool allowPartialMap = false)
    {
        if (!Directory.Exists(instance.InstallPath))
            return true;

        try
        {
            if (!Path.IsPathRooted(instance.InstallPath) || File.Exists(instance.InstallPath))
                return false;
            var installPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.InstallPath));
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (string.Equals(installPath, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                !IsSameOrChildPath(installPath, normalizedRoot))
                return false;
            if (StorageLinkBoundary.IsLinkPath(installPath, normalizedRoot, out _) ||
                CheckRepairTreeHasNoLinks(installPath) != null)
                return false;

            var mapPath = Path.Combine(installPath, ".susmodder-install.json");
            var mapExists = File.Exists(mapPath);
            var map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
            if (map == null && mapExists && !allowPartialMap)
                return false;
            if (map == null && !mapExists && !allowMissingMap)
                return false;
            if (map != null && !MapOwnedBy(map, instance.InstanceId) &&
                !(allowPartialMap && string.IsNullOrWhiteSpace(map.InstanceId)))
                return false;

            // Mapa instalacji znika OSTATNIA: po częściowym błędzie (np. plik gry zajęty przez uruchomioną grę)
            // folder nadal musi być rozpoznawalny jako ten wpis, inaczej ponowienie blokuje się na braku mapy.
            DeleteRepairTree(installPath, mapPath, normalizedRoot);
            if (File.Exists(mapPath))
                DeleteRepairFile(mapPath, normalizedRoot);
            DeleteRepairDirectory(installPath, normalizedRoot);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write($"[ModPackInstaller] Nie udało się usunąć plików zestawu do naprawy: {ex.Message}");
            return false;
        }
    }

    private static void DeleteRepairTree(string directory, string? keepFile, string root)
    {
        EnsureRepairEntryIsNotLink(directory, root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            if (string.Equals(entry, keepFile, StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.GetAttributes(entry).HasFlag(FileAttributes.Directory))
            {
                DeleteRepairTree(entry, keepFile, root);
                DeleteRepairDirectory(entry, root);
            }
            else
            {
                DeleteRepairFile(entry, root);
            }
        }
    }

    private static void DeleteRepairFile(string path, string root)
    {
        EnsureRepairEntryIsNotLink(path, root);
        File.Delete(path);
    }

    private static void DeleteRepairDirectory(string path, string root)
    {
        EnsureRepairEntryIsNotLink(path, root);
        Directory.Delete(path, recursive: false);
    }

    private static void EnsureRepairEntryIsNotLink(string path, string root)
    {
        if (StorageLinkBoundary.IsLinkPath(path, root, out _))
            throw new IOException("mod_pack_repair_path_is_link");

        // Ostatni odczyt przed kasowaniem: wcześniejszy skan drzewa nie wystarcza przy podmianie junctiona.
        // shortcut: odczyt atrybutów i delete nie są atomowe; pełne zamknięcie TOCTOU wymaga operacji na uchwytach Windows.
        if (FileSystemUtilities.IsReparsePoint(path))
            throw new IOException("mod_pack_repair_path_is_link");
    }

    private void TryDeleteRepairPath(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return;

            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || PathsEqual(fullPath, root))
                return;

            // Ręczne kasowanie sprawdza świeże atrybuty każdego wpisu; link albo błąd odczytu zatrzymuje cleanup.
            DeleteRepairTree(fullPath, keepFile: null, root);
            DeleteRepairDirectory(fullPath, root);
        }
        catch (Exception ex)
        {
            _log.Write($"[ModPackInstaller] Nie udało się usunąć katalogu tymczasowego naprawy: {ex.Message}");
        }
    }

}
