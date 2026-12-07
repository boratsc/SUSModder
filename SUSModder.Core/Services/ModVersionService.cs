using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using SUSModder.Core.Api;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Serwis do zarządzania wersjami modów - pobieranie historii, instalacja starszych wersji.
    /// </summary>
    public class ModVersionService
    {
        private readonly ISUSModderApiClient _apiClient;
        private readonly IDiagnosticsOutput _log;
        private static readonly MemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
        private const int CacheMinutes = 5;

        public ModVersionService(
            IDiagnosticsOutput log,
            ISUSModderApiClient? apiClient = null)
        {
            _log = log;
            _apiClient = apiClient ?? SUSModderApiClientProvider.TryGetDefault()
                ?? throw new InvalidOperationException("ISUSModderApiClient nie jest dostępny.");
        }

        public Task<List<ModVersionHistory>> GetVersionHistoryAsync(int modId) =>
            GetVersionHistoryAsync(modId, CancellationToken.None);

        public async Task<List<ModVersionHistory>> GetVersionHistoryAsync(
            int modId,
            CancellationToken cancellationToken)
        {
            string cacheKey = $"version_history_{modId}";

            if (_cache.TryGetValue(cacheKey, out List<ModVersionHistory>? cached))
            {
                _log.Write($"[Cache HIT] Historia wersji dla moda {modId}");
                return cached!;
            }

            try
            {
                _log.Write($"[ModVersionService] Pobieranie historii dla moda {modId}");

                var response = await _apiClient.GetCatalogVersionsAsync(
                    modId,
                    cancellationToken: cancellationToken);
                if (!response.IsSuccess || response.Data?.Versions is null)
                {
                    _log.Write($"[ModVersionService] Brak wersji dla moda {modId} (HTTP {response.StatusCode})");
                    return new List<ModVersionHistory>();
                }

                var versions = response.Data.Versions
                    .Select(v => CatalogMapper.ToModVersionHistory(v, modId))
                    .ToList();

                _log.Write($"[ModVersionService] Pobrano {versions.Count} wersji dla moda {modId}");
                _cache.Set(cacheKey, versions, TimeSpan.FromMinutes(CacheMinutes));
                return versions;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ERROR] Nieoczekiwany błąd w GetVersionHistoryAsync: {ex}");
                throw;
            }
        }

        public void ClearCache(int? modId = null)
        {
            if (modId.HasValue)
            {
                _cache.Remove($"version_history_{modId.Value}");
                _log.Write($"[Cache] Wyczyszczono cache dla moda {modId}");
            }
        }
    }
}
