using System.Collections.Generic;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;

namespace SUSModder.Core.Data
{
    /// <summary>
    /// Interfejs repozytorium dla katalogu modów (tabela mods w SQLite).
    /// Zastępuje ConfigManager/ConfigRepository do operacji CRUD.
    /// </summary>
    public interface IModRepository
    {
        /// <summary>
        /// Wczytuje wszystkie mody z bazy.
        /// Przy pierwszym wywołaniu ładuje dane do cache.
        /// </summary>
        List<ModConfiguration> GetAllMods();

        /// <summary>
        /// Zapisuje mody do bazy (upsert — nie usuwa wpisów spoza przekazanej listy).
        /// </summary>
        void SaveAllMods(List<ModConfiguration> mods);

        /// <summary>
        /// Aktualizuje pojedynczy mod w bazie.
        /// </summary>
        void UpdateMod(ModConfiguration mod);

        /// <summary>
        /// Odczyt-zmiana-zapis na aktualnych wierszach: <paramref name="mutate"/> dostaje świeże kopie
        /// wszystkich wierszy i zwraca te, które zmienił; zapisywane są tylko one. Chroni przed cofnięciem
        /// danych zapisanych w międzyczasie przez synchronizację katalogu (zapis migawki sprzed operacji).
        /// </summary>
        int UpdateMods(System.Func<List<ModConfiguration>, IEnumerable<ModConfiguration>> mutate)
        {
            var rows = GetAllMods().ConvertAll(m => m.Copy());
            var changed = new List<ModConfiguration>(mutate(rows));
            if (changed.Count > 0)
                SaveAllMods(changed);
            return changed.Count;
        }

        /// <summary>
        /// Usuwa mod z bazy po Id.
        /// </summary>
        void DeleteMod(int id);

        /// <summary>
        /// Czyści cache w pamięci.
        /// </summary>
        void ClearCache();

        /// <summary>
        /// Odświeża konfigurację z API. Zwraca true jeśli były zmiany.
        /// </summary>
        Task<bool> RefreshFromApiAsync();

        /// <summary>
        /// Stosuje zwalidowany katalog z API (merge lokalnych pól + upsert SQLite).
        /// Zwraca true, jeśli dane w bazie uległy zmianie.
        /// </summary>
        Task<bool> ApplyRemoteCatalogAsync(List<ModConfiguration> apiMods);
        /// <summary>Updates stored popularity values for the supplied mod IDs.</summary>
        bool UpdatePopularity(IReadOnlyDictionary<int, int> popularityById);

        /// <summary>
        /// Zapisuje dane VirusTotal dla konkretnego moda (UPDATE tylko kolumn Vt*).
        /// </summary>
        void SaveModVirusTotalData(int modId,
            string? scanStatus,
            string? permalink,
            string? lastCheckedAt,
            string? stats,
            string? aiReviewStatus,
            string? aiReviewSummary);
    }
}
