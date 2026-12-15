using Microsoft.Extensions.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Utilities;
using Xunit;
using PublishResult = SUSModder.Core.GameIntegration.VanillaCacheService.PublishResult;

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

        Assert.Equal(PublishResult.Published, published);
        Assert.True(_cache.IsValidExtractedCache(Extracted()));
        Assert.Equal("game", File.ReadAllText(Path.Combine(Extracted(), "Among Us.exe")));
        Assert.False(Directory.Exists(Path.Combine(staging, "payload")));
        // Właściciel (ta operacja utworzyła staging) sprząta pusty już katalog.
        _cache.DeleteOwnStaging(staging);
        Assert.False(Directory.Exists(staging));
        Assert.True(_cache.IsValidExtractedCache(Extracted()));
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

        Assert.Equal(PublishResult.ValidTargetExists, published);
        Assert.Equal("old game", File.ReadAllText(Path.Combine(foreign, "Among Us.exe")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(foreign, "user-notes.txt")));
        Assert.True(Directory.Exists(staging), "Przegrana publikacja nie może usuwać własnego stagingu.");
        // Obcy kompletny katalog jest poprawnym cache legacy — kluczowe, że nie został podmieniony.
        Assert.True(_cache.IsValidExtractedCache(foreign));
        Assert.False(Directory.Exists(Path.Combine(foreign, VanillaCacheService.CacheMarkerFileName)));
        Assert.Equal("game", File.ReadAllText(Path.Combine(staging, "payload", "Among Us.exe")));
    }

    [Fact]
    public void Publish_ExistingInvalidTarget_IsQuarantinedNotDeleted_AndCacheRecovers()
    {
        // Niepoprawny cel (np. po przerwanej starszej wersji) nie może blokować instalacji na zawsze,
        // ale jego zawartość nie może zniknąć.
        Directory.CreateDirectory(Extracted());
        File.WriteAllText(Path.Combine(Extracted(), "user-notes.txt"), "keep");
        var staging = CreateStagingWithGame();

        Assert.Equal(PublishResult.Published, _cache.TryPublishStaging(
            staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));

        Assert.True(_cache.IsValidExtractedCache(Extracted()));
        Assert.Equal("game", File.ReadAllText(Path.Combine(Extracted(), "Among Us.exe")));
        var quarantined = Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(Extracted())!, ".invalid-v1-*"));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(quarantined, "user-notes.txt")));
    }

    [Fact]
    public void Publish_TargetWithOtherManifest_IsQuarantined_MarkerlessLegacyIsNot()
    {
        var staging = CreateStagingWithGame();
        Assert.Equal(PublishResult.Published, _cache.TryPublishStaging(staging, Extracted(), "v1", "v1", VanillaAcquireSource.DepotDownloader, "old", null));

        // Ten sam klucz wersji, inny manifest: cel jest niepoprawny dla nowego producenta — odłożony, nie usunięty.
        var newer = CreateStagingWithGame();
        Assert.Equal(PublishResult.Published, _cache.TryPublishStaging(newer, Extracted(), "v1", "v1", VanillaAcquireSource.DepotDownloader, "new", null));
        Assert.True(_cache.IsValidExtractedCache(Extracted(), "new"));
        var quarantined = Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(Extracted())!, ".invalid-v1-*"));
        Assert.True(_cache.IsValidExtractedCache(quarantined, "old"));
    }

    [Fact]
    public void Publish_ConcurrentWinner_PublishesOnce_AndLoserKeepsStaging()
    {
        var first = CreateStagingWithGame();
        var second = CreateStagingWithGame();

        var firstWon = _cache.TryPublishStaging(first, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null);
        var secondWon = _cache.TryPublishStaging(second, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null);

        Assert.Equal(PublishResult.Published, firstWon);
        Assert.Equal(PublishResult.ValidTargetExists, secondWon);
        Assert.True(_cache.IsValidExtractedCache(Extracted()));
        Assert.True(Directory.Exists(second), "Przegrana publikacja sama nie usuwa stagingu.");
        // Właściciel przegranego stagingu sprząta własną kopię; opublikowany cache zostaje.
        _cache.DeleteOwnStaging(second);
        Assert.False(Directory.Exists(second));
        Assert.True(_cache.IsValidExtractedCache(Extracted()), "Sprzątanie stagingu nie dotyka opublikowanego cache.");
    }

    [Fact]
    public void Publish_NeverOverwritesExistingValidCache()
    {
        var staging = CreateStagingWithGame();
        Assert.Equal(PublishResult.Published, _cache.TryPublishStaging(staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));

        // Kompletny nowszy payload też nie nadpisuje poprawnego celu ani go nie odkłada.
        var later = _cache.CreateStaging(_root, "v1");
        FillGame(Path.Combine(later, "payload"));
        File.WriteAllText(Path.Combine(later, "payload", "Among Us.exe"), "newer");
        Assert.Equal(PublishResult.ValidTargetExists, _cache.TryPublishStaging(later, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Extracted())!, ".invalid-*"));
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
            Assert.Equal(PublishResult.Published, _cache.TryPublishStaging(
                winner, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
            _cache.DeleteOwnStaging(winner);
            return Task.CompletedTask;
        };

        var target = Path.Combine(_root, "target");
        var result = await InvokeFallbackAsync("v1", CancellationToken.None, new ModManagerUserCallbacks(), provider, target);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.True(_cache.IsValidExtractedCache(Extracted("v1")));
        Assert.True(File.Exists(archive), "Istniejące archiwum nie należy do tej operacji i musi pozostać.");
    }

    [Fact(Timeout = 30000)]
    public async Task Qr_CancelAfterProducerReturn_DoesNotPublish_AndKeepsStagingForProducer()
    {
        // Szew wymusza gałąź QR niezależnie od zapisanej sesji Steam na tej maszynie.
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build())
        {
            HasSavedCredentialsForTests = () => false
        };
        using var cts = new CancellationTokenSource();
        var releaseProducer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? producer = null;
        string? payload = null;
        var qrCalls = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            // Zwrot callbacku nie oznacza końca producenta: zapisuje on dopiero po sygnale testu.
            RunSteamQrDownloadAsync = context =>
            {
                qrCalls++;
                payload = context.ExtractedCachePath;
                producer = Task.Run(async () =>
                {
                    await releaseProducer.Task;
                    FillGame(context.ExtractedCachePath);
                });
                cts.Cancel();
                return Task.FromResult(true);
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InvokeDepotAsync(provider, callbacks, cts.Token));

        Assert.Equal(1, qrCalls);
        Assert.NotNull(payload);
        Assert.False(Directory.Exists(Extracted("v1")), "Anulowane pobieranie nie może opublikować cache.");
        Assert.True(Directory.Exists(payload), $"Staging zniknął, choć producent może jeszcze pisać: {payload}");

        // Producent kończy zapis już po anulowaniu — trafia do zachowanego stagingu, nigdy do cache.
        releaseProducer.SetResult();
        await producer!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("game", File.ReadAllText(Path.Combine(payload, "Among Us.exe")));
        Assert.False(File.Exists(Path.Combine(payload, VanillaCacheService.CacheMarkerFileName)));
        Assert.False(Directory.Exists(Extracted("v1")));
    }

    [Fact]
    public void Publish_IncompletePayload_IsNotPublished_AndPayloadAndStagingSurvive()
    {
        // Niekompletny staging nie może zostać opublikowany ani usunięty — to nie nasz wynik producenta.
        var staging = _cache.CreateStaging(_root, "v1");
        File.WriteAllText(Path.Combine(staging, "payload", "Among Us.exe"), "partial");

        Assert.Equal(PublishResult.Failed, _cache.TryPublishStaging(
            staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null));
        Assert.False(Directory.Exists(Extracted()));
        Assert.True(File.Exists(Path.Combine(staging, "payload", "Among Us.exe")));
        // Marker nie może zostać zapisany dla niekompletnego payloadu.
        Assert.False(File.Exists(Path.Combine(staging, "payload", VanillaCacheService.CacheMarkerFileName)));
    }

    [Fact]
    public void DeleteOwnStaging_RefusesDirectoryWithoutStagingName()
    {
        var foreign = Path.Combine(_root, "not-a-staging");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "keep.txt"), "keep");

        _cache.DeleteOwnStaging(foreign);

        Assert.Equal("keep", File.ReadAllText(Path.Combine(foreign, "keep.txt")));
    }

    [Fact]
    public void CreateStaging_WarnsAboutLeftoverStagings_WithoutDeletingThem()
    {
        var leftovers = Enumerable.Range(0, VanillaCacheService.LeftoverStagingWarningThreshold)
            .Select(_ => CreateStagingWithGame())
            .ToArray();
        var messages = new List<string>();

        var fresh = _cache.CreateStaging(_root, "v1", messages.Add);

        var warning = Assert.Single(messages);
        Assert.All(leftovers, l => Assert.Contains(l, warning));
        Assert.All(leftovers, l => Assert.True(File.Exists(Path.Combine(l, "payload", "Among Us.exe"))));
        Assert.True(Directory.Exists(fresh));
    }

    [Fact]
    public void CreateStaging_RemovesOnlyStaleLeftovers_AndKeepsFreshForeignAndValidCache()
    {
        var parent = Path.GetDirectoryName(Extracted())!;
        Directory.CreateDirectory(Path.Combine(parent, "v0"));
        File.WriteAllText(Path.Combine(parent, "v0", "keep.txt"), "cache");
        var staleStaging = MakeLeftover(parent, ".staging-v1-old", VanillaCacheService.StagingMaxAge + TimeSpan.FromHours(1));
        var freshStaging = MakeLeftover(parent, ".staging-v1-new", TimeSpan.FromHours(1));
        var staleInvalid = MakeLeftover(parent, ".invalid-v1-old", VanillaCacheService.InvalidMaxAge + TimeSpan.FromDays(1));
        var youngInvalid = MakeLeftover(parent, ".invalid-v1-young", TimeSpan.FromDays(3));
        var foreign = MakeLeftover(parent, "not-ours-old", TimeSpan.FromDays(60));

        _cache.CreateStaging(_root, "v1");

        Assert.False(Directory.Exists(staleStaging));
        Assert.False(Directory.Exists(staleInvalid));
        Assert.True(Directory.Exists(freshStaging));
        Assert.True(Directory.Exists(youngInvalid));
        Assert.True(Directory.Exists(foreign));
        Assert.Equal("cache", File.ReadAllText(Path.Combine(parent, "v0", "keep.txt")));
    }

    private static string MakeLeftover(string parent, string name, TimeSpan age)
    {
        var path = Path.Combine(parent, name);
        Directory.CreateDirectory(Path.Combine(path, "payload"));
        File.WriteAllText(Path.Combine(path, "payload", "Among Us.exe"), "game");
        Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
        return path;
    }

    [Fact]
    public async Task Fallback_ExtractionError_RemovesOwnStaging_AndKeepsArchive()
    {
        var archive = VanillaCacheService.GetArchivePath(_root, "v1");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(archive, new byte[1000]);
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        provider.ExtractForTests = (_, path, _, _, _) =>
        {
            // Częściowy zapis pełnej kopii gry, potem błąd: każda próba zostawiałaby nową kopię.
            FillGame(path);
            throw new InvalidOperationException("symulowany błąd rozpakowywania");
        };

        var result = await InvokeFallbackAsync("v1", CancellationToken.None, new ModManagerUserCallbacks(), provider, Path.Combine(_root, "target"));

        Assert.False(result.Success);
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Extracted())!, ".staging-*"));
        Assert.True(File.Exists(archive), "Wspólne archiwum nie jest kasowane przy błędzie rozpakowania.");
    }

    [Fact]
    public async Task Fallback_EmptyExtractedTargetFromInterruptedRun_DoesNotBlockInstall()
    {
        var archive = VanillaCacheService.GetArchivePath(_root, "v1");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(archive, new byte[1000]);
        Directory.CreateDirectory(Extracted());
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        provider.ExtractForTests = (_, path, _, _, _) =>
        {
            FillGame(path);
            return Task.CompletedTask;
        };
        var target = Path.Combine(_root, "target");

        var result = await InvokeFallbackAsync("v1", CancellationToken.None, new ModManagerUserCallbacks(), provider, target);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.True(_cache.IsValidExtractedCache(Extracted()));
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(Extracted())!, ".invalid-v1-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Depot_CancelAfterProducerReturn_PublishesNoCache_StagingKeptOnlyForQr(bool hasSavedCredentials)
    {
        // Gałąź (zapisana sesja vs QR) wybiera test, nie stan konfiguracji Steam na maszynie.
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build())
        {
            HasSavedCredentialsForTests = () => hasSavedCredentials
        };
        using var cts = new CancellationTokenSource();
        string? producerPath = null;
        var producerCalls = 0;
        void FillAndCancel(string payload)
        {
            producerCalls++;
            producerPath = Path.GetDirectoryName(payload);
            FillGame(payload);
            // Proces DD zwraca powodzenie w tym samym momencie, w którym użytkownik anuluje.
            cts.Cancel();
        }

        var qrUsed = false;
        provider.RunDownloadForTests = (payload, _, _, _, _) => { FillAndCancel(payload); return Task.CompletedTask; };
        var callbacks = new ModManagerUserCallbacks
        {
            RunSteamQrDownloadAsync = context => { qrUsed = true; FillAndCancel(context.ExtractedCachePath); return Task.FromResult(true); }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeDepotAsync(provider, callbacks, cts.Token));

        Assert.Equal(1, producerCalls);
        Assert.Equal(!hasSavedCredentials, qrUsed);

        Assert.False(Directory.Exists(Extracted("v1")), "Anulowane pobieranie nie może opublikować cache.");
        Assert.NotNull(producerPath);
        // DD z zapisaną sesją: zwrot RunDownloadAsync potwierdza wyjście procesu, więc własny staging jest sprzątany.
        // QR: zwrot dialogu po anulowaniu nie jest takim potwierdzeniem — staging zostaje.
        Assert.Equal(!hasSavedCredentials, Directory.Exists(producerPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Depot_ProducerError_RemovesStagingOnlyAfterConfirmedExit(bool confirmedExit)
    {
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build())
        {
            HasSavedCredentialsForTests = () => true,
            RunDownloadForTests = (payload, _, _, _, _) =>
            {
                FillGame(payload);
                // Niezerowy kod po czekaniu na wyjście procesu vs limit czasu/Kill bez potwierdzenia.
                throw confirmedExit
                    ? new SUSModder.Core.GameIntegration.Steam.DepotDownloaderExitedException("kod 1")
                    : new InvalidOperationException("limit czasu");
            }
        };

        var result = await InvokeDepotAsync(provider, new ModManagerUserCallbacks(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Extracted("v1")));
        var stagings = Directory.GetDirectories(Path.GetDirectoryName(Extracted("v1"))!, ".staging-*");
        Assert.Equal(confirmedExit ? 0 : 1, stagings.Length);
    }

    [Fact(Timeout = 60000)]
    public void Publish_ParallelRecoveryOfInvalidTarget_NeverQuarantinesFreshCache()
    {
        // Wiele prób zwiększa szansę trafienia w okno wyścigu; bariera startuje obie publikacje naraz.
        for (var i = 0; i < 20; i++)
        {
            var version = $"p{i}";
            var target = Extracted(version);
            Directory.CreateDirectory(target);
            var stagings = new[] { _cache.CreateStaging(_root, version), _cache.CreateStaging(_root, version) };
            foreach (var staging in stagings)
                FillGame(Path.Combine(staging, "payload"));
            using var barrier = new Barrier(2);
            var timeouts = 0;

            var results = stagings
                .Select(staging => Task.Run(() =>
                {
                    if (!barrier.SignalAndWait(TimeSpan.FromSeconds(20)))
                        Interlocked.Increment(ref timeouts);
                    return _cache.TryPublishStaging(staging, target, version, version, VanillaAcquireSource.Fallback7z, null, null);
                }))
                .ToArray();
            Task.WaitAll(results, TestContext.Current.CancellationToken);

            Assert.Equal(0, timeouts);
            Assert.Single(results, r => r.Result == PublishResult.Published);
            Assert.Single(results, r => r.Result == PublishResult.ValidTargetExists);
            Assert.True(_cache.IsValidExtractedCache(target));
            // Odłożony jest tylko pierwotny pusty katalog, nigdy świeżo opublikowany cache.
            var quarantined = Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(target)!, $".invalid-{version}-*"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(quarantined));
        }
    }

    [Fact]
    public void Publish_QuarantineFailure_IsReportedAsFailure_WithReasonInLog()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Odmowę przeniesienia wymuszamy prawami katalogu Unix.");
            return;
        }

        Directory.CreateDirectory(Extracted());
        var staging = CreateStagingWithGame();
        var parent = Path.GetDirectoryName(Extracted())!;
        var messages = new List<string>();
        File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            if (CanWrite(parent))
            {
                Assert.Skip("Środowisko (np. root) pomija prawa katalogu, odmowy nie da się wymusić.");
                return;
            }

            var result = _cache.TryPublishStaging(staging, Extracted(), "v1", "v1", VanillaAcquireSource.Fallback7z, null, null, messages.Add);

            Assert.Equal(PublishResult.Failed, result);
            Assert.Contains(messages, m => m.Contains("Nie udało się odłożyć niepoprawnego cache", StringComparison.Ordinal));
            Assert.True(Directory.Exists(Extracted()), "Niepoprawny cel nie może zniknąć.");
        }
        finally
        {
            File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Depot_EmptyExtractedTargetFromInterruptedRun_DoesNotBlockInstall()
    {
        Directory.CreateDirectory(Extracted("v1"));
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build())
        {
            HasSavedCredentialsForTests = () => true,
            RunDownloadForTests = (payload, _, _, _, _) => { FillGame(payload); return Task.CompletedTask; }
        };

        var result = await InvokeDepotAsync(provider, new ModManagerUserCallbacks(), CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("game", File.ReadAllText(Path.Combine(_root, "target", "Among Us.exe")));
        Assert.True(_cache.IsValidExtractedCache(Extracted("v1"), "m1"));
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(Extracted("v1"))!, ".invalid-v1-*"));
    }

    private static bool CanWrite(string directory)
    {
        var probe = Path.Combine(directory, ".probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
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
            new ProgressReporter(), new NullDiagnosticsOutput(), callbacks, ct, null, false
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
