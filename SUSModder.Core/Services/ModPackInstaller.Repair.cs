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

// Wspólny stan naprawy, raportowanie postępu i typy wewnętrzne. Logika:
// Repair.Resume (sprawdzenie i plan), Repair.Execute (przebieg), Repair.Cleanup (kasowanie plików),
// Repair.Verify (walidacja celu i weryfikacja), Repair.Epic (izolowana instalacja gry Epic).
public sealed partial class ModPackInstaller
{
    private static readonly ConcurrentDictionary<string, byte> ActiveRepairs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ostatni stabilny kod porażki instalacji gry (Epic) w bieżącej naprawie.</summary>
    private string? LastEpicFailureCode;

    /// <summary>
    /// Katalog tymczasowy operacji naprawy Epic. Aplikacja nie ustawia go (używa katalogu tymczasowego systemu);
    /// testy wstrzykują katalog sandboxu, żeby operacja nie mogła trafić w konfigurację użytkownika.
    /// </summary>
    private string? _repairTempDirectory;

    private void ReportRepairProgress(IProgress<(int percent, string message)>? progress, int percent, string message)
    {
        try
        {
            progress?.Report((percent, message));
        }
        catch (Exception ex)
        {
            _log.Write($"[ModPackInstaller] Błąd raportowania postępu naprawy: {ex.Message}");
        }
    }

    private sealed class RepairPreparation
    {
        public required ModPackRepairCheckResult Check { get; init; }
        public RepairPlan? Plan { get; init; }
    }

    private sealed class RepairTarget
    {
        public string? ErrorCode { get; init; }
        public string? InstallPath { get; init; }
    }

    private sealed class RepairPlan
    {
        public required string InstanceId { get; init; }
        public required string DisplayName { get; init; }
        public required string PackCode { get; init; }
        public required string Origin { get; init; }
        public required string Platform { get; init; }
        public required string InstallPath { get; init; }
        public required ModConfiguration FullMod { get; init; }
        public required ModPack Pack { get; init; }
        public required IReadOnlyList<ModConfiguration> Catalog { get; init; }

        /// <summary>Ponowienie po wcześniejszej awarii: wpis czeka wstrzymany, stare lub częściowe pliki mogą jeszcze istnieć.</summary>
        public bool ResumeFromInProgress { get; init; }
    }

    /// <summary>Punkty styku dla testów wewnętrznych (bez wystawiania API na zewnątrz Core).</summary>
    internal static class RepairTestHooks
    {
        /// <summary>
        /// Wstrzykuje katalog tymczasowy operacji naprawy Epic (tylko testy). Domyślnie naprawa używa
        /// katalogu tymczasowego systemu; test nigdy nie może dopuścić, by był to katalog konfiguracji użytkownika.
        /// </summary>
        internal static void SetRepairTempDirectory(ModPackInstaller installer, string? directory)
            => installer._repairTempDirectory = directory;

        /// <summary>Wstrzykuje fabrykę managera izolowanej instalacji gry dla naprawy Epic (produkcja: null → fail-closed).</summary>
        internal static void SetIsolatedEpicManagerFactory(
            ModPackInstaller installer,
            Func<IDiagnosticsOutput, string, string, IIsolatedEpicGameInstaller>? factory)
            => installer._repairEpicManagerFactory = factory;

        /// <summary>Produkcyjne sprzątanie katalogu tymczasowego naprawy (bez podążania za linkami).</summary>
        internal static void TryDeleteRepairPath(ModPackInstaller installer, string path)
            => installer.TryDeleteRepairPath(path);
    }

}
