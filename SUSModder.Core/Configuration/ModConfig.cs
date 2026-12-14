using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;
using SUSModder.Core.Repositories;
using SUSModder.Core.Services;

namespace SUSModder.Core.Configuration
{
    public class ModConfiguration : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private bool _isSelected;
        private bool _isInstalled;
        private string? _compatibilityEmoji;
        private string? _compatibilityDescription;
        private string? _compatibilityWarning;

        /// <summary>
        /// Odłączona kopia wpisu, używana do przywracania stanu po nieudanej operacji.
        /// MemberwiseClone zamiast round-tripu JSON, bo część pól ma [JsonIgnore].
        /// </summary>
        /// <remarks>Lista wydań jest kopiowana osobno; elementy <see cref="ModRelease"/> pozostają współdzielone.
        /// Subskrybenci zdarzeń nie przechodzą do kopii.</remarks>
        public ModConfiguration Copy()
        {
            var copy = (ModConfiguration)MemberwiseClone();
            copy.AvailableReleases = new List<ModRelease>(AvailableReleases);
            copy.PropertyChanged = null;
            return copy;
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        /// <summary>
        /// Pole dynamiczne wskazujące czy mod DLL jest zainstalowany w docelowym modzie FULL
        /// (nie serializowane do JSON)
        /// </summary>
        [JsonIgnore]
        public bool IsInstalled
        {
            get => _isInstalled;
            set
            {
                if (_isInstalled != value)
                {
                    _isInstalled = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInstalled)));
                }
            }
        }

        /// <summary>
        /// Emoji kompatybilności (dla UI)
        /// </summary>
        [JsonIgnore]
        public string? CompatibilityEmoji
        {
            get => _compatibilityEmoji;
            set
            {
                if (_compatibilityEmoji != value)
                {
                    _compatibilityEmoji = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompatibilityEmoji)));
                }
            }
        }

        /// <summary>
        /// Opis kompatybilności (dla UI)
        /// </summary>
        [JsonIgnore]
        public string? CompatibilityDescription
        {
            get => _compatibilityDescription;
            set
            {
                if (_compatibilityDescription != value)
                {
                    _compatibilityDescription = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompatibilityDescription)));
                }
            }
        }

        /// <summary>
        /// Ostrzeżenie o kompatybilności (dla UI)
        /// </summary>
        [JsonIgnore]
        public string? CompatibilityWarning
        {
            get => _compatibilityWarning;
            set
            {
                if (_compatibilityWarning != value)
                {
                    _compatibilityWarning = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompatibilityWarning)));
                }
            }
        }

        [JsonPropertyName("Id")]
        public int Id { get; set; }

        [JsonPropertyName("ModName")]
        public string ModName { get; set; } = string.Empty;

        [JsonPropertyName("Popularity30d")]
        public int Popularity30d { get; set; }

        [JsonPropertyName("PngFileName")]
        public string PngFileName { get; set; } = string.Empty;

        [JsonPropertyName("InstallPath")]
        public string? InstallPath { get; set; }

        [JsonPropertyName("GitHubRepoOrLink")]
        public string GitHubRepoOrLink { get; set; } = string.Empty;

        [JsonPropertyName("EpicGitHubRepoOrLink")]
        public string? EpicGitHubRepoOrLink { get; set; }

        [JsonPropertyName("ModType")]
        public string ModType { get; set; } = string.Empty;

        [JsonPropertyName("DllInstallPath")]
        public string? DllInstallPath { get; set; }

        [JsonPropertyName("ModVersion")]
        public string ModVersion { get; set; } = string.Empty;

        [JsonPropertyName("LastUpdated")]
        public DateTime? LastUpdated { get; set; }

        [JsonPropertyName("AmongVersion")]
        public string AmongVersion { get; set; } = string.Empty;

        [JsonPropertyName("Description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("HasRoles")]
        public bool? HasRoles { get; set; }

        /// <summary>
        /// URL serwera modowanego regionu Among Us dla tego moda.
        /// Używane do live lookupu stanu lobby (np. "https://au-eu.duikbo.at").
        /// Opcjonalne — jeśli null, live lookup nie jest dostępny.
        /// Ustawiane przez API backendowy dla modów z DLL Bridge.
        /// </summary>
        [JsonPropertyName("LobbyRegionBaseUrl")]
        public string? LobbyRegionBaseUrl { get; set; } = null;

        /// <summary>
        /// Czy mod wspiera udostępnianie kodów lobby (lobby board).
        /// Ustawiane przez API backendowy. Panel lobby wyświetlany tylko dla modów
        /// z SupportsLobbySharing == true.
        /// </summary>
        [JsonPropertyName("SupportsLobbySharing")]
        public bool SupportsLobbySharing { get; set; } = false;

        // ── Wersje beta (3.1-11) — dane katalogu, nie stan instalacji ──

        /// <summary>
        /// True, gdy katalogowy <see cref="ModVersion"/> jest wydaniem beta.
        /// Stan zainstalowanego kanału żyje w Installation Map (FullMod.IsBeta).
        /// </summary>
        [JsonPropertyName("IsBeta")]
        public bool IsBeta { get; set; }

        /// <summary>Najnowsze stabilne wydanie z katalogu (null = brak danych/legacy).</summary>
        [JsonPropertyName("LatestStableVersion")]
        public string? LatestStableVersion { get; set; }

        /// <summary>Najnowsze wydanie beta z katalogu (null = brak bety lub tryb legacy).</summary>
        [JsonPropertyName("LatestBetaVersion")]
        public string? LatestBetaVersion { get; set; }

        /// <summary>
        /// Addytywna lista wydań katalogowych. Pusta lista = brak danych
        /// (tryb legacy lub serwer nie zwrócił pola) — nie oznacza braku wersji.
        /// </summary>
        [JsonPropertyName("AvailableReleases")]
        public List<ModRelease> AvailableReleases { get; set; } = new();

        // ── VirusTotal cache (DB-only, nie z API) ──

        /// <summary>
        /// Status skanu VT: clean / suspicious / malicious / pending / unknown / null.
        /// </summary>
        [JsonIgnore]
        public string? VtScanStatus { get; set; }

        /// <summary>
        /// Link do pełnego raportu na virustotal.com.
        /// </summary>
        [JsonIgnore]
        public string? VtPermalink { get; set; }

        /// <summary>
        /// Kiedy ostatnio sprawdzono raport (ISO 8601).
        /// </summary>
        [JsonIgnore]
        public string? VtLastCheckedAt { get; set; }

        /// <summary>
        /// Statystyki detekcji jako JSON string (malicious, suspicious, undetected, harmless).
        /// </summary>
        [JsonIgnore]
        public string? VtStats { get; set; }

        /// <summary>
        /// Status AI review.
        /// </summary>
        [JsonIgnore]
        public string? VtAiReviewStatus { get; set; }

        /// <summary>
        /// Podsumowanie AI review (tekst z backendu).
        /// </summary>
        [JsonIgnore]
        public string? VtAiReviewSummary { get; set; }

    }

    public static class ConfigManager
    {

        // Repozytorium SQLite (ustawiane przez DI)
        private static Data.IModRepository? _modRepository;
        private static Data.TouConfigRepository? _touConfigRepository;

        /// <summary>
        /// Ustawia repozytorium SQLite. Wywoływane podczas inicjalizacji aplikacji (DI).
        /// Po ustawieniu, ConfigManager deleguje wszystkie operacje do SQLite.
        /// </summary>
        public static void SetRepository(Data.IModRepository repository)
        {
            _modRepository = repository ?? throw new ArgumentNullException(nameof(repository));
            System.Diagnostics.Debug.WriteLine("[ConfigManager] SQLite repository set.");
        }

        /// <summary>
        /// Sprawdza czy repozytorium SQLite jest dostępne.
        /// </summary>
        public static bool IsUsingSqlite => _modRepository != null;

        /// <summary>
        /// Ustawia repozytorium konfiguracji ToU.
        /// </summary>
        public static void SetTouConfigRepository(Data.TouConfigRepository repository)
        {
            _touConfigRepository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        private static T RequireRepository<T>(T? repository) where T : class =>
            repository ?? throw new InvalidOperationException("ConfigManager wymaga repozytorium SQLite — baza danych nie została zainicjalizowana.");

        public static void AddTouConfig(string hash) => RequireRepository(_touConfigRepository).AddConfig(hash);

        public static System.Collections.Generic.List<Models.TouConfig> GetTouConfigs() =>
            RequireRepository(_touConfigRepository).GetAllConfigs();

        public static List<ModConfiguration> LoadConfig() => RequireRepository(_modRepository).GetAllMods();

        public static async Task<List<ModConfiguration>> LoadConfigAsync() => RequireRepository(_modRepository).GetAllMods();

        public static async Task<bool> RefreshConfigFromApiAsync() => await RequireRepository(_modRepository).RefreshFromApiAsync();

        public static void SaveConfig(List<ModConfiguration> configs) =>
            RequireRepository(_modRepository).SaveAllMods(configs);

        /// <inheritdoc cref="Data.IModRepository.UpdateMods"/>
        public static int UpdateMods(Func<List<ModConfiguration>, IEnumerable<ModConfiguration>> mutate) =>
            RequireRepository(_modRepository).UpdateMods(mutate);

        /// <summary>
        /// Ręcznie unieważnia cache konfiguracji (cache żyje w repozytorium).
        /// </summary>
        public static void InvalidateConfigCache() => _modRepository?.ClearCache();

        private static void MergeInstallDataFromPrevious(List<ModConfiguration> target, List<ModConfiguration> previous)
        {
            foreach (var targetMod in target)
            {
                var prev = previous.FirstOrDefault(p =>
                    p.ModName.Equals(targetMod.ModName, StringComparison.OrdinalIgnoreCase));

                if (prev == null)
                    continue;

                if (string.IsNullOrWhiteSpace(targetMod.InstallPath) && !string.IsNullOrWhiteSpace(prev.InstallPath))
                    targetMod.InstallPath = prev.InstallPath;

                if (targetMod.Popularity30d == 0 && prev.Popularity30d > 0)
                    targetMod.Popularity30d = prev.Popularity30d;

                if (string.IsNullOrWhiteSpace(targetMod.ModVersion) && !string.IsNullOrWhiteSpace(prev.ModVersion))
                    targetMod.ModVersion = prev.ModVersion;

                if (string.IsNullOrWhiteSpace(targetMod.AmongVersion) && !string.IsNullOrWhiteSpace(prev.AmongVersion))
                    targetMod.AmongVersion = prev.AmongVersion;

                if (!targetMod.LastUpdated.HasValue && prev.LastUpdated.HasValue)
                    targetMod.LastUpdated = prev.LastUpdated;

            }
        }

    }
}
