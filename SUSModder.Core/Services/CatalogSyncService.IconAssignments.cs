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
    /// <summary>
    /// Synchronizuje oczekiwane referencje ikon (3.1-04).
    ///
    /// Metadane globalne są sprawdzane warunkowo przy własnym ETagu — również po 304
    /// katalogu, bo zmiana ikony globalnej nie musi zmieniać ETagu katalogu. Przypisania
    /// per mod commitujemy wyłącznie z kompletnej, zwalidowanej migawki katalogu.
    /// Błąd sieci, ucięta odpowiedź lub nieobsługiwany schemat zachowują ostatni dobry
    /// stan przypisań; żadne przypisanie nie jest usuwane w wyniku błędu.
    /// </summary>
    private async Task SyncIconAssignmentsAsync(
        IReadOnlyList<CatalogItemDto>? catalogItems,
        bool catalogComplete,
        CancellationToken cancellationToken)
    {
        var repository = _iconAssignments;
        if (repository is null)
            return;

        var nowUtc = DateTime.UtcNow;
        var metaState = _syncState.Get(IconMetaStateKey);

        // Schemat potwierdzony w poprzedniej udanej synchronizacji — służy do wykrycia
        // przejścia 0 → 1 (powrót backendu do kontraktu wersjonowanego).
        var previousSchema = metaState?.SchemaVersion ?? 0;

        try
        {
            var response = await _apiClient.GetCatalogMetaAsync(metaState?.ETag, cancellationToken);

            if (response.IsNotModified)
            {
                // Metadane bez zmian — schemat pozostaje taki sam, więc przejścia nie ma.
                // Metadane 304 nie potwierdzają zmiany schematu i nie wyzwalają dodatkowego
                // zdarzenia; UI zachowuje swoją bieżącą decyzję o wersjonowanych ikonach.
                var confirmedSchema = previousSchema;
                if (confirmedSchema != IconSchemaVersion)
                    return;

                var unchanged = new List<IconAssignmentChange>();
                if (catalogComplete && catalogItems is not null)
                    ApplyModAssignments(unchanged, catalogItems, confirmedSchema);

                RaiseIconAssignmentsChanged(unchanged, schemaActive: true);
                return;
            }

            if (!response.IsSuccess || response.Data is null)
            {
                _syncState.SaveFailure(IconMetaStateKey, $"HTTP_{response.StatusCode}", nowUtc, ComputeNextAttemptUtc(metaState));
                return;
            }

            var meta = response.Data;
            var schemaVersion = meta.IconsSchemaVersion ?? 0;
            _syncState.SaveSuccess(IconMetaStateKey, response.ETag, meta.IconsRevision, nowUtc, schemaVersion);

            // Przejście potwierdzone odpowiedzią: 0 → 1 (aktywacja) albo 1 → 0 (wycofanie).
            var schemaTransition = schemaVersion != previousSchema;

            if (schemaVersion != IconSchemaVersion)
            {
                // Backend potwierdził brak obsługiwanego schematu — UI wraca do ścieżki legacy.
                _log.Write("[CatalogSync] icons schema unsupported - legacy fallback");
                RaiseIconAssignmentsChanged(
                    Array.Empty<IconAssignmentChange>(),
                    schemaActive: false,
                    clearVersionedIcons: true,
                    schemaTransition: schemaTransition);
                return;
            }

            var changes = new List<IconAssignmentChange>();
            ApplyGlobalAssignment(changes, IconAssignmentKeys.GlobalVanilla, meta.Icons?.Vanilla, meta.Icons?.VanillaMemberPresent == true, schemaVersion);
            ApplyGlobalAssignment(changes, IconAssignmentKeys.GlobalDll, meta.Icons?.Dll, meta.Icons?.DllMemberPresent == true, schemaVersion);

            if (catalogComplete && catalogItems is not null)
                ApplyModAssignments(changes, catalogItems, schemaVersion);

            RaiseIconAssignmentsChanged(changes, schemaActive: true, schemaTransition: schemaTransition);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Write($"[CatalogSync] icon metadata refresh failed: {ex.Message}");
            _syncState.SaveFailure(IconMetaStateKey, "EXCEPTION", nowUtc, ComputeNextAttemptUtc(metaState));
            // Ostatni dobry stan przypisań zostaje — błąd transportu niczego nie kasuje.
        }
    }

    /// <summary>
    /// Stosuje przypisanie ikony globalnej. Człon nieobecny w ładunku nie zmienia
    /// poprzedniego przypisania; jawne null zapisuje trwały tombstone.
    /// </summary>
    private void ApplyGlobalAssignment(
        List<IconAssignmentChange> changes,
        string assignmentKey,
        CatalogIconDto? icon,
        bool memberPresent,
        int schemaVersion)
    {
        if (icon is null)
        {
            if (!memberPresent)
                return;

            ApplyRemoval(changes, assignmentKey, schemaVersion);
            return;
        }

        ApplyReference(changes, assignmentKey, icon, schemaVersion);
    }

    /// <summary>Stosuje przypisania ikon modów z kompletnej migawki katalogu.</summary>
    private void ApplyModAssignments(
        List<IconAssignmentChange> changes,
        IReadOnlyList<CatalogItemDto> items,
        int schemaVersion)
    {
        foreach (var item in items)
        {
            if (item.Id <= 0)
                continue;

            var assignmentKey = IconAssignmentKeys.ForMod(item.Id);

            if (item.Icon is null)
            {
                if (!item.IconMemberPresent)
                    continue;

                ApplyRemoval(changes, assignmentKey, schemaVersion);
                continue;
            }

            ApplyReference(changes, assignmentKey, item.Icon, schemaVersion);
        }
    }

    /// <summary>
    /// Zapisuje trwały tombstone: jawne null w schemacie 1 oznacza usunięcie przypisania.
    /// Wiersz pozostaje w bazie, aby odróżnić „usunięte” od „nigdy nie było przypisania”.
    /// </summary>
    private void ApplyRemoval(List<IconAssignmentChange> changes, string assignmentKey, int schemaVersion)
    {
        var repository = _iconAssignments!;
        var existing = repository.Get(assignmentKey);
        if (existing is { IsRemoved: true } && existing.SchemaVersion == schemaVersion)
            return;

        repository.MarkRemoved(assignmentKey, schemaVersion);
        changes.Add(new IconAssignmentChange { AssignmentKey = assignmentKey, Reference = null });
    }

    /// <summary>Zapisuje oczekiwaną referencję zasobu (bez zmiany ścieżki legacy).</summary>
    private void ApplyReference(
        List<IconAssignmentChange> changes,
        string assignmentKey,
        CatalogIconDto icon,
        int schemaVersion)
    {
        var repository = _iconAssignments!;

        if (!IsStructurallyValid(icon))
        {
            // Nieprawidłowa referencja nie jest zapisywana i nie usuwa poprzedniej.
            _log.Write($"[CatalogSync] icon reference invalid for {assignmentKey} - keeping last good");
            return;
        }

        var existing = repository.Get(assignmentKey);
        if (existing is { IsRemoved: false } &&
            existing.SchemaVersion == schemaVersion &&
            string.Equals(existing.Sha256, icon.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return; // Bez zmian — bez zapisu i bez zdarzenia.
        }

        repository.Upsert(new IconAssignment
        {
            AssignmentKey = assignmentKey,
            IsRemoved = false,
            AssetId = icon.AssetId,
            Url = icon.Url,
            Sha256 = icon.Sha256,
            ContentType = icon.ContentType,
            SizeBytes = icon.SizeBytes,
            SchemaVersion = schemaVersion,
            UpdatedAtUtc = DateTime.UtcNow
        });

        changes.Add(new IconAssignmentChange { AssignmentKey = assignmentKey, Reference = icon });
    }

    /// <summary>Strukturalna walidacja referencji (walidację hosta robi warstwa pobierania).</summary>
    private static bool IsStructurallyValid(CatalogIconDto icon) =>
        !string.IsNullOrWhiteSpace(icon.AssetId) &&
        !string.IsNullOrWhiteSpace(icon.Url) &&
        !string.IsNullOrWhiteSpace(icon.ContentType) &&
        icon.SizeBytes > 0 &&
        icon.Sha256 is { Length: 64 } sha && sha.All(Uri.IsHexDigit);

    private void RaiseIconAssignmentsChanged(
        IReadOnlyList<IconAssignmentChange> changes,
        bool schemaActive,
        bool clearVersionedIcons = false,
        bool schemaTransition = false)
    {
        // Zdarzenie jest potrzebne także wtedy, gdy nie zmieniło się żadne przypisanie,
        // ale zmieniła się aktywność schematu (np. 0 → 1 po powrocie backendu do
        // kontraktu wersjonowanego). Bez tego UI pozostałoby w trybie legacy do restartu.
        if (changes.Count == 0 && !clearVersionedIcons && !schemaTransition)
            return;

        IconAssignmentsChanged?.Invoke(this, new IconAssignmentsChangedEventArgs
        {
            Changes = changes,
            IsSchemaActive = schemaActive,
            ClearVersionedIcons = clearVersionedIcons,
            SchemaTransition = schemaTransition
        });
    }
}
