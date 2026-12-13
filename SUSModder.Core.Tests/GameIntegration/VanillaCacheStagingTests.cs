using Microsoft.Extensions.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Bezpieczeństwo lokalnego cache vanilla: producent pisze do unikalnego stagingu, publikacja
/// nie nadpisuje istniejącego celu, a porzucony staging nigdy nie jest traktowany jako cache.
/// Tylko katalogi tymczasowe — brak instalacji gry i sieci.
/// </summary>
public sealed class VanillaCacheStagingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
    private readonly VanillaCacheService _cache = new();

    private string Extracted(string version = "v1") => VanillaCacheService.GetExtractedPath(_root, version);

    private string CreateStagingWithGame(string version = "v1")
    {
        var staging = _cache.CreateStaging(_root, version);
        FillGame(Path.Combine(staging, "payload"));
        return staging;
    }

    private static void FillGame(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "Among Us_Data"));
        File.WriteAllText(Path.Combine(directory, "Among Us.exe"), "game");
    }

    [Fact]
    public void StagingPaths_AreUnique_AndNextToExtracted()
    {
        var first = _cache.CreateStaging(_root, "v1");
        var second = _cache.CreateStaging(_root, "v1");

        Assert.NotEqual(first, second);
        Assert.True(Directory.Exists(Path.Combine(first, "payload")));
        Assert.Equal(Path.GetDirectoryName(Extracted()), Path.GetDirectoryName(first));
        Assert.False(_cache.IsValidExtractedCache(first), "Opróżniony staging nie może uchodzić za gotowy cache.");
    }

    [Fact]
    public void Publish_WithoutExistingTarget_BecomesValidCache_AndStagingIsGone()
    {
        var staging = CreateStagingWithGame();

        var published = _cache.TryPublishStaging(
            staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null);

        Assert.True(published);
        Assert.True(_cache.IsValidExtractedCache(Extracted()));
        Assert.Equal("game", File.ReadAllText(Path.Combine(Extracted(), "Among Us.exe")));
        // Po przeniesieniu payloadu agent nie kasuje katalogu stagingu: nazwa nie dowodzi własności.
        Assert.False(Directory.Exists(Path.Combine(staging, "payload")));
        _cache.TryDeleteOwnStaging(staging);
        Assert.True(Directory.Exists(staging), "Sprzątanie stage'u nie usuwa katalogu bez dowodu własności.");
    }

    [Fact]
    public void Publish_StagingPayloadJunction_DoesNotWriteMarkerOutsideCache()
    {
        var staging = _cache.CreateStaging(_root, "v1");
        var payload = Path.Combine(staging, "payload");
        Directory.Delete(payload);
        var outside = Path.Combine(_root, "outside");
        FillGame(outside);
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(outside, payload))
        {
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            Assert.Throws<IOException>(() => _cache.TryPublishStaging(
                staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
            Assert.False(File.Exists(Path.Combine(outside, VanillaCacheService.CacheMarkerFileName)));
            Assert.False(Directory.Exists(Extracted()));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(payload);
        }
    }

    [Fact]
    public void Publish_ExistingForeignTarget_IsNotOverwrittenOrDeleted()
    {
        var foreign = Extracted();
        Directory.CreateDirectory(Path.Combine(foreign, "Among Us_Data"));
        File.WriteAllText(Path.Combine(foreign, "Among Us.exe"), "old game");
        File.WriteAllText(Path.Combine(foreign, "user-notes.txt"), "keep");
        var staging = CreateStagingWithGame();

        var published = _cache.TryPublishStaging(
            staging, foreign, "v1", "v1", VanillaAcquireSource.Fallback7z, null, null);

        Assert.False(published);
        Assert.Equal("old game", File.ReadAllText(Path.Combine(foreign, "Among Us.exe")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(foreign, "user-notes.txt")));
        Assert.True(Directory.Exists(staging), "Przegrana publikacja nie może usuwać własnego stagingu.");
        // Obcy kompletny katalog jest poprawnym cache legacy — kluczowe, że nie został podmieniony.
        Assert.True(_cache.IsValidExtractedCache(foreign));
        Assert.False(Directory.Exists(Path.Combine(foreign, VanillaCacheService.CacheMarkerFileName)));
        Assert.Equal("game", File.ReadAllText(Path.Combine(staging, "payload", "Among Us.exe")));
    }

    [Fact]
    public void Publish_ExistingEmptyTarget_IsNotOverwritten()
    {
        Directory.CreateDirectory(Extracted());
        var staging = CreateStagingWithGame();

        Assert.False(_cache.TryPublishStaging(
            staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
        Assert.False(Directory.Exists(Path.Combine(Extracted(), "Among Us.exe")));
        // Pusty obcy katalog nie ma struktury gry, więc nie jest cache — ale nie został nadpisany.
        Assert.False(_cache.IsValidExtractedCache(Extracted()));
    }

    [Fact]
    public void Publish_ConcurrentWinner_PublishesOnce_AndLoserKeepsStaging()
    {
        var first = CreateStagingWithGame();
        var second = CreateStagingWithGame();

        var firstWon = _cache.TryPublishStaging(first, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null);
        var secondWon = _cache.TryPublishStaging(second, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null);

        Assert.True(firstWon);
        Assert.False(secondWon);
        Assert.True(_cache.IsValidExtractedCache(Extracted()));
        Assert.True(Directory.Exists(second), "Staging przegranego zostaje do sprawdzenia.");
        _cache.TryDeleteOwnStaging(second);
        Assert.True(Directory.Exists(second), "Sama nazwa stagingu nie wystarcza, by go usunąć.");
        Assert.True(_cache.IsValidExtractedCache(Extracted()), "Sprzątanie stagingu nie dotyka opublikowanego cache.");
    }

    [Fact]
    public void Publish_NeverOverwritesExistingValidCache()
    {
        var staging = CreateStagingWithGame();
        Assert.True(_cache.TryPublishStaging(staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));

        var later = _cache.CreateStaging(_root, "v1");
        File.WriteAllText(Path.Combine(later, "payload", "Among Us.exe"), "newer");
        Assert.False(_cache.TryPublishStaging(later, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
        Assert.Equal("game", File.ReadAllText(Path.Combine(Extracted(), "Among Us.exe")));
    }

    [Fact]
    public async Task Fallback_LegacyMarkerlessCacheAtExtracted_IsReusedAndNotOverwritten()
    {
        var archive = VanillaCacheService.GetArchivePath(_root, "v1");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(archive, new byte[1000]);

        // Cudzy kompletny katalog cache bez markera (poprawny legacy): nowe rozpakowanie nie może go podmienić.
        var foreign = Extracted();
        Directory.CreateDirectory(Path.Combine(foreign, "Among Us_Data"));
        File.WriteAllText(Path.Combine(foreign, "Among Us.exe"), "partial legacy");

        Assert.True(_cache.IsValidExtractedCache(foreign), "Założenie testu: markerless legacy z pełną strukturą jest cache.");

        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        provider.ExtractForTests = (_, path, _, _, _) =>
        {
            FillGame(path);
            return Task.CompletedTask;
        };

        // Legacy cache jest trafieniem — fallback go używa, nie rozpakowuje i nie usuwa archiwum.
        var target = Path.Combine(_root, "target");
        var result = await InvokeFallbackAsync("v1", CancellationToken.None, new ModManagerUserCallbacks(), provider, target);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("partial legacy", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.Equal("partial legacy", File.ReadAllText(Path.Combine(foreign, "Among Us.exe")));
        Assert.False(Directory.Exists(Path.Combine(foreign, VanillaCacheService.CacheMarkerFileName)));
    }

    [Fact]
    public async Task Fallback_CorrelationWinnerAtTarget_ReusesValidatedCache()
    {
        var archive = VanillaCacheService.GetArchivePath(_root, "v1");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(archive, new byte[1000]);

        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        provider.ExtractForTests = (_, path, _, _, _) =>
        {
            FillGame(path);
            // Równoległy producent wygrywa publikację, zanim przegrany próbuje opublikować.
            var winner = _cache.CreateStaging(_root, "v1");
            FillGame(Path.Combine(winner, "payload"));
            Assert.True(_cache.TryPublishStaging(
                winner, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
            _cache.TryDeleteOwnStaging(winner);
            return Task.CompletedTask;
        };

        var target = Path.Combine(_root, "target");
        var result = await InvokeFallbackAsync("v1", CancellationToken.None, new ModManagerUserCallbacks(), provider, target);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.True(_cache.IsValidExtractedCache(Extracted("v1")));
        Assert.True(File.Exists(archive), "Istniejące archiwum nie należy do tej operacji i musi pozostać.");
    }

    [Fact]
    public async Task Qr_CancelAfterProducerFinished_DoesNotPublishStrangerPayload_AndKeepsIt()
    {
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        var method = typeof(SteamVanillaProvider).GetMethod(
            "TryDepotDownloaderAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        using var cts = new CancellationTokenSource();
        string? producerPath = null;
        var callbacks = new ModManagerUserCallbacks
        {
            // Producent trwa (zwrot nie oznacza zakończenia procesu) i użytkownik anuluje —
            // staging zostaje porzucony, nigdy nie staje się cache i nie jest kasowany.
            RunSteamQrDownloadAsync = context =>
            {
                producerPath = Path.GetDirectoryName(context.ExtractedCachePath)!;
                // Proces producenta domyka zapis dopiero po zwrocie/w anulowaniu (jak strumień stdout DD):
                // katalog stagingu nie może zniknąć, zanim to zrobi.
                var payload = context.ExtractedCachePath;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        Directory.CreateDirectory(Path.Combine(payload, "Among Us_Data"));
                        File.WriteAllText(Path.Combine(payload, "Among Us.exe"), "partial");
                        await Task.Delay(150, CancellationToken.None);
                        File.WriteAllText(Path.Combine(payload, "Among Us.exe"), "game");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[VanillaCacheStagingTests] Producent: {ex.Message}");
                    }
                });
                cts.Cancel();
                return Task.FromResult(true);
            }
        };
        var manifest = new SteamManifestInfo { AmongVersion = "v1", ManifestId = "m1" };
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "v1", "v1", _root, Extracted("v1"), Path.Combine(_root, "target"), manifest,
            new ProgressReporter(), new NullDiagnosticsOutput(), callbacks, cts.Token
        })!;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.False(Directory.Exists(Extracted("v1")));
        Assert.NotNull(producerPath);
        var payload = Path.Combine(producerPath, "payload");
        Assert.True(Directory.Exists(producerPath), $"Staging zniknął: {producerPath}");
        Assert.True(Directory.Exists(payload), $"Payload zniknął; zawartość stagingu: [{string.Join(",", Directory.EnumerateFileSystemEntries(producerPath))}]");
        Assert.False(_cache.IsValidExtractedCache(payload), "Porzucony staging nigdy nie jest gotowym cache.");
    }

    [Fact]
    public void Publish_IncompletePayload_IsNotPublished_AndPayloadAndStagingSurvive()
    {
        // Niekompletny staging nie może zostać opublikowany ani usunięty — to nie nasz wynik producenta.
        var staging = _cache.CreateStaging(_root, "v1");
        File.WriteAllText(Path.Combine(staging, "payload", "Among Us.exe"), "partial");

        Assert.False(_cache.TryPublishStaging(
            staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
        Assert.False(Directory.Exists(Extracted()));
        Assert.True(File.Exists(Path.Combine(staging, "payload", "Among Us.exe")));
        // Marker nie może zostać zapisany dla niekompletnego payloadu.
        Assert.False(File.Exists(Path.Combine(staging, "payload", VanillaCacheService.CacheMarkerFileName)));
    }

    [Fact]
    public void TryDeleteOwnStaging_RefusesForeignDirectory()
    {
        var foreign = Path.Combine(_root, "not-a-staging");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "keep.txt"), "keep");

        _cache.TryDeleteOwnStaging(foreign);

        Assert.Equal("keep", File.ReadAllText(Path.Combine(foreign, "keep.txt")));
    }

    [Fact]
    public void TryDeleteOwnStaging_ExistingStagingWithData_IsNotDeleted()
    {
        // Nazwa .staging-* nie dowodzi własności: katalog z danymi mógł powstać pod tą ścieżką później.
        var staging = CreateStagingWithGame();
        var sentinel = Path.Combine(staging, "payload", "user-notes.txt");
        File.WriteAllText(sentinel, "keep");

        _cache.TryDeleteOwnStaging(staging);

        Assert.Equal("keep", File.ReadAllText(sentinel));
        Assert.Equal("game", File.ReadAllText(Path.Combine(staging, "payload", "Among Us.exe")));
    }

    [Fact]
    public async Task Depot_CancelAfterProducerReturn_PublishesNoCache_AndKeepsStaging()
    {
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        using var cts = new CancellationTokenSource();
        string? producerPath = null;
        void FillAndCancel(string payload)
        {
            producerPath = Path.GetDirectoryName(payload);
            FillGame(payload);
            // Proces DD zwraca powodzenie w tym samym momencie, w którym użytkownik anuluje.
            cts.Cancel();
        }

        // Deterministycznie dla obu gałęzi (zależnej od zapisanych danych logowania): obie kończą anulowaniem.
        provider.RunDownloadForTests = (payload, _, _, _, _) => { FillAndCancel(payload); return Task.CompletedTask; };
        var callbacks = new ModManagerUserCallbacks
        {
            RunSteamQrDownloadAsync = context => { FillAndCancel(context.ExtractedCachePath); return Task.FromResult(true); }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeDepotAsync(provider, callbacks, cts.Token));

        Assert.False(Directory.Exists(Extracted("v1")), "Anulowane pobieranie nie może opublikować cache.");
        Assert.NotNull(producerPath);
        Assert.True(Directory.Exists(Path.Combine(producerPath, "payload")),
            $"Staging/payload nie może zniknąć po anulowaniu: {producerPath}");
    }

    private async Task<VanillaAcquireResult> InvokeDepotAsync(
        SteamVanillaProvider provider,
        ModManagerUserCallbacks callbacks,
        CancellationToken ct)
    {
        var method = typeof(SteamVanillaProvider).GetMethod(
            "TryDepotDownloaderAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var manifest = new SteamManifestInfo { AmongVersion = "v1", ManifestId = "m1" };
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "v1", "v1", _root, Extracted("v1"), Path.Combine(_root, "target"), manifest,
            new ProgressReporter(), new NullDiagnosticsOutput(), callbacks, ct
        })!;
        return await task;
    }

    private async Task<VanillaAcquireResult> InvokeFallbackAsync(
        string storageVersion,
        CancellationToken ct,
        ModManagerUserCallbacks callbacks,
        SteamVanillaProvider provider,
        string target)
    {
        // Ten sam szew refleksyjny co pozostałe testy fallbacku; archiwum już istnieje, więc sieć nie jest używana.
        var method = typeof(SteamVanillaProvider).GetMethod(
            "AcquireViaFallback7zAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            storageVersion, storageVersion, _root, Extracted(storageVersion), target, null,
            new ProgressReporter(), new NullDiagnosticsOutput(), callbacks, ct, null
        })!;

        return await task;
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root))
            return;

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            // Porzucony staging z testu QR może być zajęty chwilę po procesie — nie wywracaj przez sprzątanie.
            System.Diagnostics.Debug.WriteLine($"[VanillaCacheStagingTests] Sprzątanie: {ex.Message}");
        }
    }

    private sealed class ProgressReporter : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
    }
}
