using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services;

public sealed partial class CatalogSyncService
{
    public const string CatalogStateKey = "catalog.config";
    public const string CompatibilityStateKey = "compatibility.snapshot";

    /// <summary>
    /// Klucz stanu synchronizacji metadanych ikon (3.1-04). Osobny ETag, bo zmiana
    /// globalnej ikony nie musi zmieniać ETagu katalogu.
    /// </summary>
    public const string IconMetaStateKey = "catalog.icons.meta";

    /// <summary>Wersja schematu kontraktu ikon obsługiwana przez klienta (3.1-04).</summary>
    public const int IconSchemaVersion = 1;

    private static readonly TimeSpan CatalogMinInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CompatibilityMinInterval = TimeSpan.FromMinutes(2);

    private readonly ISUSModderApiClient _apiClient;
    private readonly IModRepository _modRepository;
    private readonly CatalogSyncStateRepository _syncState;
    private readonly CompatibilityCacheRepository _compatibilityCache;
    private readonly IconAssignmentRepository? _iconAssignments;
    private readonly IDiagnosticsOutput _log;
    private readonly SemaphoreSlim _catalogFlight = new(1, 1);
    private readonly SemaphoreSlim _compatibilityFlight = new(1, 1);

    /// <summary>
    /// Zgłasza zmiany przypisań ikon po synchronizacji katalogu (3.1-04).
    /// Wywoływane na wątku synchronizacji — UI przechodzi na wątek interfejsu.
    /// </summary>
    public event EventHandler<IconAssignmentsChangedEventArgs>? IconAssignmentsChanged;

    public CatalogSyncService(
        ISUSModderApiClient apiClient,
        IModRepository modRepository,
        CatalogSyncStateRepository syncState,
        CompatibilityCacheRepository compatibilityCache,
        IDiagnosticsOutput log,
        IconAssignmentRepository? iconAssignments = null)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _modRepository = modRepository ?? throw new ArgumentNullException(nameof(modRepository));
        _syncState = syncState ?? throw new ArgumentNullException(nameof(syncState));
        _compatibilityCache = compatibilityCache ?? throw new ArgumentNullException(nameof(compatibilityCache));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _iconAssignments = iconAssignments;
    }

    /// <summary>
    /// True, gdy ostatnia udana odpowiedź metadanych potwierdziła obsługiwany schemat
    /// kontraktu ikon. UI używa tego, aby zdecydować, czy wiązać ikonę wersjonowaną.
    /// </summary>
    public bool IsVersionedIconSchemaActive =>
        _syncState.Get(IconMetaStateKey)?.SchemaVersion == IconSchemaVersion;

    /// <summary>Migawka wszystkich zapisanych przypisań ikon (wraz z tombstonami).</summary>
    public IReadOnlyList<IconAssignment> GetIconAssignments() =>
        _iconAssignments?.GetAll() ?? Array.Empty<IconAssignment>();

    /// <summary>Przypisanie ikony o podanym stabilnym kluczu (albo null).</summary>
    public IconAssignment? GetIconAssignment(string assignmentKey) => _iconAssignments?.Get(assignmentKey);

    /// <summary>
    /// True, gdy zapisana rewizja ikon różni się od podanej (np. z lekkiego pingu
    /// metadanych statusu API). Pozwala odświeżyć same ikony bez czekania na
    /// pełny, 15-minutowy cykl katalogu.
    /// </summary>
    public bool IsIconMetadataStale(string? iconsRevision)
    {
        var state = _syncState.Get(IconMetaStateKey);
        if (state is null)
            return true;

        // Rewizja rośnie przy każdej zmianie roli globalnej; to najczulszy sygnał.
        if (!string.Equals(state.LastModified, iconsRevision, StringComparison.Ordinal))
            return true;

        // Potwierdzony schemat 0 przy tej samej rewizji to świadomy tryb legacy —
        // nie odpyłujemy backendu co 30 s.
        return false;
    }

    /// <summary>
    /// Odświeża wyłącznie metadane ikon (role globalne), z własnym ETagiem
    /// i bez pobierania katalogu. Przypisania modów pozostają z ostatniej
    /// kompletnej migawki katalogu.
    /// </summary>
    public async Task RefreshIconAssignmentsAsync(CancellationToken cancellationToken = default)
    {
        if (IsInBackoff(IconMetaStateKey))
            return;

        await SyncIconAssignmentsAsync(null, catalogComplete: false, cancellationToken);
    }

    /// <summary>
    /// Odświeża przypisania ikon — globalne i per-mod — bez zapisywania katalogu
    /// do repozytorium. Ikony modów przychodzą wyłącznie w pozycjach katalogu,
    /// więc samo <c>catalog-meta</c> nie wystarcza. Żądanie katalogu jest warunkowe
    /// (ETag), a stan katalogu pozostaje nietknięty, aby normalny sync nadal
    /// wykrył zmiany wersji i odświeżył listę modów.
    /// </summary>
    public async Task RefreshIconAssignmentsFromCatalogAsync(CancellationToken cancellationToken = default)
    {
        if (IsInBackoff(IconMetaStateKey) || IsInBackoff(CatalogStateKey))
            return;

        if (!await _catalogFlight.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
            return;

        try
        {
            var state = _syncState.Get(CatalogStateKey);
            var fetch = await FetchCatalogAsync(state?.ETag, cancellationToken);
            if (fetch.NotModified)
            {
                // Katalog bez zmian: mogą zmienić się tylko role globalne.
                await SyncIconAssignmentsAsync(null, catalogComplete: false, cancellationToken);
                return;
            }

            if (fetch.Complete && fetch.Items.Count > 0)
                await SyncIconAssignmentsAsync(fetch.Items, catalogComplete: true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Write($"[CatalogSync] icon catalog refresh failed: {ex.Message}");
        }
        finally
        {
            _catalogFlight.Release();
        }
    }

    private async Task<SusModderApiResult<List<CatalogPopularityItemDto>>?> FetchPopularitySafelyAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await _apiClient.GetCatalogPopularityAsync(30, cancellationToken);
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            _log.Write($"[CatalogSync] popularity fetch unavailable: {ex.Message}");
            return null;
        }
    }

    public async Task<CatalogSyncResult> RefreshCatalogIfDueAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (!force && IsInBackoff(CatalogStateKey))
        {
            return OfflineResult(CatalogStateKey, CatalogSyncStatus.SkippedBackoff);
        }

        if (!force && !IsDue(CatalogStateKey, CatalogMinInterval))
        {
            var meta = _syncState.Get(CatalogStateKey);
            return new CatalogSyncResult
            {
                Status = CatalogSyncStatus.NotModified,
                ETag = meta?.ETag,
                ModCount = _modRepository.GetAllMods().Count,
                LastSuccessUtc = meta?.LastSuccessUtc
            };
        }

        if (!await _catalogFlight.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
        {
            return new CatalogSyncResult { Status = CatalogSyncStatus.Failed, ErrorMessage = "catalog sync busy" };
        }

        try
        {
            return await RefreshCatalogCoreAsync(force, cancellationToken);
        }
        finally
        {
            _catalogFlight.Release();
        }
    }

    public async Task<CatalogSyncResult> RefreshCompatibilityIfDueAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (!force && IsInBackoff(CompatibilityStateKey))
        {
            return new CatalogSyncResult
            {
                Status = CatalogSyncStatus.SkippedBackoff,
                ModCount = _compatibilityCache.Count()
            };
        }

        if (!force && !IsDue(CompatibilityStateKey, CompatibilityMinInterval) && _compatibilityCache.Count() > 0)
        {
            var meta = _syncState.Get(CompatibilityStateKey);
            return new CatalogSyncResult
            {
                Status = CatalogSyncStatus.NotModified,
                ETag = meta?.ETag,
                ModCount = _compatibilityCache.Count(),
                LastSuccessUtc = meta?.LastSuccessUtc
            };
        }

        if (!await _compatibilityFlight.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
        {
            return new CatalogSyncResult { Status = CatalogSyncStatus.Failed, ErrorMessage = "compatibility sync busy" };
        }

        try
        {
            return await RefreshCompatibilityCoreAsync(cancellationToken);
        }
        finally
        {
            _compatibilityFlight.Release();
        }
    }

    private async Task<CatalogSyncResult> RefreshCatalogCoreAsync(bool force, CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        var state = _syncState.Get(CatalogStateKey);
        var localCount = _modRepository.GetAllMods().Count;
        var popularityChanged = false;

        try
        {
            var popularityTask = FetchPopularitySafelyAsync(cancellationToken);
            var fetch = await FetchCatalogAsync(force ? null : state?.ETag, cancellationToken);
            var popularity = await popularityTask;
            var storedMods = _modRepository.GetAllMods();
            var storedById = storedMods.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First().Popularity30d);
            try
            {
                if (popularity is { IsSuccess: true, IsDegraded: false, Data: not null })
                {
                    var popularityById = popularity.Data.Where(x => x is not null).GroupBy(x => x.Id).ToDictionary(x => x.Key, x => Math.Max(0, x.First().Popularity));
                    foreach (var mod in fetch.Mods)
                    {
                        if (popularityById.TryGetValue(mod.Id, out var value))
                            mod.Popularity30d = value;
                        else if (storedById.TryGetValue(mod.Id, out var stored))
                            mod.Popularity30d = stored;
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Write($"[CatalogSync] popularity feed invalid; keeping stored values: {ex.Message}");
                foreach (var mod in fetch.Mods)
                    if (storedById.TryGetValue(mod.Id, out var stored))
                        mod.Popularity30d = stored;
                popularity = null;
            }

            if (fetch.NotModified)
            {
                if (popularity is { IsSuccess: true, IsDegraded: false, Data: not null })
                {
                    try
                    {
                        var popularityById = popularity.Data.Where(x => x is not null)
                            .GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First().Popularity);
                        popularityChanged = _modRepository.UpdatePopularity(popularityById);
                    }
                    catch (Exception ex)
                    {
                        _log.Write($"[CatalogSync] popularity feed invalid; keeping stored values: {ex.Message}");
                    }
                }

                _syncState.SaveSuccess(CatalogStateKey, fetch.ETag ?? state?.ETag, null, nowUtc);

                // Katalog bez zmian nie oznacza braku zmian ikon — metadane globalne
                // są sprawdzane warunkowo i przy własnym ETagu, także po 304 katalogu.
                await SyncIconAssignmentsAsync(null, false, cancellationToken);

                return new CatalogSyncResult
                {
                    Status = popularityChanged ? CatalogSyncStatus.Updated : CatalogSyncStatus.NotModified,
                    ETag = fetch.ETag ?? state?.ETag,
                    ModCount = localCount,
                    LastSuccessUtc = nowUtc
                };
            }

            if (fetch.Mods.Count == 0)
            {
                _syncState.SaveFailure(CatalogStateKey, "EMPTY_RESPONSE", nowUtc, ComputeNextAttemptUtc(state));
                if (localCount > 0)
                {
                    return OfflineResult(CatalogStateKey, CatalogSyncStatus.OfflineUsingCache,
                        "Pusta odpowiedź API — użyto lokalnego katalogu.");
                }

                return new CatalogSyncResult
                {
                    Status = CatalogSyncStatus.InvalidResponse,
                    ErrorMessage = "Pusta odpowiedź katalogu",
                    ModCount = 0
                };
            }

            if (!fetch.Complete)
            {
                _syncState.SaveFailure(CatalogStateKey, "PARTIAL_RESPONSE", nowUtc, ComputeNextAttemptUtc(state));
                await SyncIconAssignmentsAsync(null, catalogComplete: false, cancellationToken);
                if (localCount > 0)
                {
                    return OfflineResult(CatalogStateKey, CatalogSyncStatus.OfflineUsingCache,
                        "Niekompletna odpowiedź katalogu — użyto lokalnego katalogu.");
                }

                return new CatalogSyncResult
                {
                    Status = CatalogSyncStatus.InvalidResponse,
                    ErrorMessage = "Niekompletna odpowiedź katalogu",
                    ModCount = 0
                };
            }

            if (!ValidateCatalog(fetch.Mods, localCount, out var validationError))
            {
                _syncState.SaveFailure(CatalogStateKey, "INVALID_RESPONSE", nowUtc, ComputeNextAttemptUtc(state));
                if (localCount > 0)
                {
                    return OfflineResult(CatalogStateKey, CatalogSyncStatus.OfflineUsingCache, validationError);
                }

                return new CatalogSyncResult
                {
                    Status = CatalogSyncStatus.InvalidResponse,
                    ErrorMessage = validationError,
                    ModCount = localCount
                };
            }

            if (popularity is not { IsSuccess: true, IsDegraded: false, Data: not null })
                foreach (var mod in fetch.Mods)
                    if (storedById.TryGetValue(mod.Id, out var stored))
                        mod.Popularity30d = stored;
            var changed = await _modRepository.ApplyRemoteCatalogAsync(fetch.Mods);
            _syncState.SaveSuccess(CatalogStateKey, fetch.ETag, null, nowUtc);

            // Przypisania ikon commitujemy dopiero po pełnej, zwalidowanej migawce katalogu.
            await SyncIconAssignmentsAsync(fetch.Items, fetch.Complete, cancellationToken);

            return new CatalogSyncResult
            {
                Status = changed ? CatalogSyncStatus.Updated : CatalogSyncStatus.NotModified,
                ETag = fetch.ETag,
                ModCount = fetch.Mods.Count,
                LastSuccessUtc = nowUtc
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Write($"[CatalogSync] catalog refresh failed: {ex.Message}");
            _syncState.SaveFailure(CatalogStateKey, "EXCEPTION", nowUtc, ComputeNextAttemptUtc(state));

            if (localCount > 0)
            {
                return OfflineResult(CatalogStateKey, CatalogSyncStatus.OfflineUsingCache, ex.Message);
            }

            return new CatalogSyncResult
            {
                Status = CatalogSyncStatus.Failed,
                ErrorMessage = ex.Message,
                ModCount = localCount
            };
        }
    }

    private async Task<CatalogSyncResult> RefreshCompatibilityCoreAsync(CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        var state = _syncState.Get(CompatibilityStateKey);
        var cachedCount = _compatibilityCache.Count();

        try
        {
            var response = await _apiClient.GetCompatibilitySnapshotAsync(
                onlyCurrentVersions: true,
                ifNoneMatch: state?.ETag,
                cancellationToken: cancellationToken);

            if (response.IsNotModified)
            {
                _syncState.SaveSuccess(CompatibilityStateKey, response.ETag ?? state?.ETag, null, nowUtc);
                return new CatalogSyncResult
                {
                    Status = CatalogSyncStatus.NotModified,
                    ETag = response.ETag ?? state?.ETag,
                    ModCount = cachedCount,
                    LastSuccessUtc = nowUtc
                };
            }

            if (!response.IsSuccess || response.Data?.Entries is null)
            {
                _syncState.SaveFailure(CompatibilityStateKey, $"HTTP_{response.StatusCode}", nowUtc, ComputeNextAttemptUtc(state));
                if (cachedCount > 0)
                {
                    return new CatalogSyncResult
                    {
                        Status = CatalogSyncStatus.OfflineUsingCache,
                        ModCount = cachedCount,
                        LastSuccessUtc = state?.LastSuccessUtc
                    };
                }

                return new CatalogSyncResult
                {
                    Status = CatalogSyncStatus.Failed,
                    ErrorMessage = response.Error?.Message ?? $"HTTP {response.StatusCode}",
                    ModCount = 0
                };
            }

            var entries = response.Data.Entries
                .Select(e => new CompatibilityCacheEntry
                {
                    FullModId = e.FullModId,
                    FullModVersion = e.FullModVersion,
                    DllModId = e.DllModId,
                    DllModVersion = e.DllModVersion,
                    Status = CompatibilityMerger.NormalizeStatusCode(e.Status),
                    IsExactVersion = e.IsExactVersion,
                    Warning = e.Warning,
                    SourceUpdatedAt = response.Data.GeneratedAtUtc ?? response.Data.Revision,
                    FetchedAtUtc = nowUtc
                })
                .ToList();

            _compatibilityCache.SaveSnapshot(entries, response.Data.Revision ?? response.ETag, nowUtc);
            _syncState.SaveSuccess(CompatibilityStateKey, response.ETag ?? response.Data.Revision, null, nowUtc);

            return new CatalogSyncResult
            {
                Status = CatalogSyncStatus.Updated,
                ETag = response.ETag ?? response.Data.Revision,
                ModCount = entries.Count,
                LastSuccessUtc = nowUtc
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Write($"[CatalogSync] compatibility refresh failed: {ex.Message}");
            _syncState.SaveFailure(CompatibilityStateKey, "EXCEPTION", nowUtc, ComputeNextAttemptUtc(state));

            if (cachedCount > 0)
            {
                return new CatalogSyncResult
                {
                    Status = CatalogSyncStatus.OfflineUsingCache,
                    ModCount = cachedCount,
                    LastSuccessUtc = state?.LastSuccessUtc,
                    ErrorMessage = ex.Message
                };
            }

            return new CatalogSyncResult
            {
                Status = CatalogSyncStatus.Failed,
                ErrorMessage = ex.Message,
                ModCount = 0
            };
        }
    }

    private async Task<(List<ModConfiguration> Mods, List<CatalogItemDto> Items, bool Complete, string? ETag, bool NotModified)> FetchCatalogAsync(
        string? etag,
        CancellationToken cancellationToken)
    {
        var allItems = new List<CatalogItemDto>();
        const int pageSize = 200;
        var offset = 0;
        int? total = null;
        string? responseEtag = etag;
        var notModified = false;
        var complete = true;

        while (true)
        {
            var page = await _apiClient.GetCatalogAsync(
                new CatalogQuery { Offset = offset, Limit = pageSize },
                ifNoneMatch: offset == 0 ? etag : null,
                cancellationToken: cancellationToken);

            if (page.IsNotModified)
            {
                notModified = true;
                responseEtag = page.ETag ?? etag;
                break;
            }

            if (!page.IsSuccess || page.Data is null)
            {
                if (allItems.Count > 0)
                {
                    // Ucięta odpowiedź — migawka nie jest kompletna i nie może być
                    // traktowana jako pełny zestaw przypisań ikon.
                    complete = false;
                    break;
                }

                return ([], [], false, page.ETag, false);
            }

            responseEtag = page.ETag ?? responseEtag;
            allItems.AddRange(page.Data);
            total ??= page.Meta?.Total;

            if (page.Data.Count == 0 ||
                page.Data.Count < pageSize ||
                (total.HasValue && allItems.Count >= total.Value))
                break;

            offset += pageSize;
        }

        if (notModified)
            return ([], [], complete, responseEtag, true);

        if (total.HasValue && allItems.Count != total.Value)
            complete = false;

        var mods = allItems
            .Select(item => CatalogMapper.ToModConfiguration(item, _apiClient))
            .ToList();

        return (mods, allItems, complete, responseEtag, false);
    }

    private bool IsDue(string key, TimeSpan minInterval)
    {
        var state = _syncState.Get(key);
        if (state?.LastSuccessUtc is null)
            return true;

        return DateTime.UtcNow - state.LastSuccessUtc.Value >= minInterval;
    }

    private bool IsInBackoff(string key)
    {
        var state = _syncState.Get(key);
        return state?.NextAllowedAttemptUtc is DateTime next && next > DateTime.UtcNow;
    }

    private CatalogSyncResult OfflineResult(string key, CatalogSyncStatus status, string? message = null)
    {
        var meta = _syncState.Get(key);
        return new CatalogSyncResult
        {
            Status = status,
            ETag = meta?.ETag,
            ModCount = key == CatalogStateKey ? _modRepository.GetAllMods().Count : _compatibilityCache.Count(),
            LastSuccessUtc = meta?.LastSuccessUtc,
            ErrorMessage = message
        };
    }

    private static DateTime ComputeNextAttemptUtc(CatalogSnapshotMetadata? state)
    {
        var failures = (state?.FailureCount ?? 0) + 1;
        var delayMinutes = failures switch
        {
            1 => 1,
            2 => 2,
            3 => 5,
            _ => 15
        };
        var jitterSeconds = Random.Shared.Next(0, 30);
        return DateTime.UtcNow.AddMinutes(delayMinutes).AddSeconds(jitterSeconds);
    }
}
