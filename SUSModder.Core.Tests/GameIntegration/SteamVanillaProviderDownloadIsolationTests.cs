using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Równoległy fallback 7z: każda operacja pisze do prywatnego pliku, a wspólne archiwum jest
/// publikowane dopiero po ukończeniu i weryfikacji SHA-256, bez nadpisywania i bez usuwania.
/// Tylko katalogi tymczasowe i lokalny serwer HTTP — żadnych prawdziwych instalacji.
/// </summary>
public sealed class SteamVanillaProviderDownloadIsolationTests : IDisposable
{
    private const string DownloadPath = "/downloads/vanilla/test";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));

    private string Archive => VanillaCacheService.GetArchivePath(_root, "test");

    [Fact]
    public async Task Fallback_ExistingForeignArchive_IsNeverDeletedOnExtractionError()
    {
        Directory.CreateDirectory(_root);
        var foreign = new byte[1000];
        Random.Shared.NextBytes(foreign);
        File.WriteAllBytes(Archive, foreign);
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(false); }
        };

        var (result, log) = await InvokeAsync(callbacks);

        Assert.False(result.Success);
        Assert.Equal(1, prompts);
        // Dyskryminator: archiwum obcej operacji nie może zniknąć ani zostać zmienione.
        Assert.Equal(foreign, File.ReadAllBytes(Archive));
        Assert.Contains(log.Messages, m => m.Contains("Błąd rozpakowywania 7z", StringComparison.Ordinal));
    }

    [Fact(Timeout = 30000)]
    public async Task Fallback_LoopbackHttpBackend_DoesNotSendAuthorizationHeader()
    {
        Directory.CreateDirectory(_root);
        using var server = new SingleResponseHttpServer(new byte[] { 1, 2, 3 }, DownloadPath);
        var apiBaseUrl = new Uri(server.Url).GetLeftPart(UriPartial.Authority);
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(false) };

        await InvokeAsync(callbacks, apiBaseUrl: apiBaseUrl);

        // Loopback przez HTTP nie jest originem backendu (wymagany HTTPS): token nie może wyjść na żądaniu.
        Assert.Contains($"GET {DownloadPath} ", server.RequestText, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization:", server.RequestText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(Timeout = 30000)]
    public async Task Fallback_CancelDuringDownload_LeavesNoPartialTempOrSharedArchive()
    {
        Directory.CreateDirectory(_root);
        using var stall = new StallAfterBytesServer(100);
        using var cts = new CancellationTokenSource();
        var provider = new SteamVanillaProvider(ConfigurationFor(stall.BaseUrl));
        // Anulujemy dopiero po zapisaniu pierwszych bajtów do pliku pobrania; gdy zapis nie ruszy, limit testu go obleje.
        var partialWritten = false;
        var progress = new ProgressReporter((_, message) =>
        {
            if (message == "ModOperations.Vanilla.Progress.Downloading7z")
            {
                partialWritten = true;
                cts.Cancel();
            }
        });

        // Anulowanie w trakcie pobierania nie może pozostawić częściowego pliku (prywatnego ani wspólnego).
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(new ModManagerUserCallbacks(), cts.Token, stall.BaseUrl, provider, progress: progress));

        Assert.True(partialWritten, "Anulowanie musi nastąpić po zapisie części pliku.");
        Assert.False(File.Exists(Archive), "Częściowe pobranie nie może stać się wspólnym archiwum.");
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_TwoParallelDownloads_PublishOnce_AndLoserNeverDeletesWinner()
    {
        var archiveBytes = CreateSevenZip();
        var sha = Sha256Verifier.ComputeHex(archiveBytes);
        // Osobny jednorazowy serwer na operację: brak wspólnego gniazda i deterministyczna odpowiedź.
        using var serverA = new SingleResponseHttpServer(
            archiveBytes, DownloadPath, new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        using var serverB = new SingleResponseHttpServer(
            archiveBytes, DownloadPath, new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        // Bariera tuż przed publikacją: obie operacje mają ukończone, zweryfikowane pobranie i publikują naraz.
        using var publishBarrier = new Barrier(2);
        var reachedPublish = 0;
        var barrierTimeouts = 0;
        var extractionSources = new System.Collections.Concurrent.ConcurrentBag<string>();

        SteamVanillaProvider ProviderFor(string baseUrl)
        {
            var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(baseUrl)));
            provider.BeforeArchivePublishForTests = _ =>
            {
                Interlocked.Increment(ref reachedPublish);
                if (!publishBarrier.SignalAndWait(TimeSpan.FromSeconds(20)))
                    Interlocked.Increment(ref barrierTimeouts);
            };
            provider.ExtractForTests = (source, payload, _, _, _) =>
            {
                extractionSources.Add(source);
                // Pusty payload: cache nie powstaje, więc sprzątanie archiwum nie zaciera wyniku publikacji.
                Directory.CreateDirectory(payload);
                return Task.CompletedTask;
            };
            return provider;
        }

        var first = Task.Run(() => InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, ApiBaseUrlOf(serverA.Url), ProviderFor(serverA.Url)));
        var second = Task.Run(() => InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, ApiBaseUrlOf(serverB.Url), ProviderFor(serverB.Url)));
        var results = await Task.WhenAll(first, second);

        var diagnostics = $"{Failure(results[0].Result, results[0].Log)}{Environment.NewLine}{Failure(results[1].Result, results[1].Log)}";
        Assert.Equal(2, Volatile.Read(ref reachedPublish));
        Assert.Equal(0, Volatile.Read(ref barrierTimeouts));
        // Dokładnie jedna operacja przegrała publikację; zwycięzca rozpakowuje wspólny plik, przegrany własny.
        Assert.True(1 == results.Count(r => r.Log.Messages.Any(m => m.Contains("Równoległe pobranie opublikowało archiwum", StringComparison.Ordinal))), diagnostics);
        Assert.Single(extractionSources, s => s == Archive);
        Assert.Single(extractionSources, s => s.EndsWith(".download", StringComparison.Ordinal));
        // Payload nie jest publikowany, więc obie operacje kończą się porażką rozpakowania, nie pobrania.
        Assert.False(results[0].Result.Success, diagnostics);
        Assert.False(results[1].Result.Success, diagnostics);
        Assert.True(File.Exists(Archive), $"Archiwum zniknęło.{Environment.NewLine}{diagnostics}");
        Assert.Equal(sha, Sha256Verifier.ComputeHex(File.ReadAllBytes(Archive)));
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task Fallback_ShaMismatch_UndeletableTemp_IsNeverExtracted()
    {
        Directory.CreateDirectory(_root);
        // Katalog stagingu zostaje zapisywalny, żeby ewentualna ekstrakcja mogła się zacząć (dyskryminator).
        Directory.CreateDirectory(Path.GetDirectoryName(VanillaCacheService.GetExtractedPath(_root, "test"))!);
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        var foreign = new byte[1200];
        Random.Shared.NextBytes(foreign);
        FileStream? lockHandle = null;
        string? rejectedTemp = null;
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            rejectedTemp = tempPath;
            var bad = new byte[1500];
            Random.Shared.NextBytes(bad);
            File.WriteAllBytes(tempPath, bad);
            // Równoległa operacja publikuje inne bajty, a usunięcie odrzuconego pliku się nie udaje
            // (Windows: otwarty uchwyt; Unix: katalog tylko do odczytu).
            File.WriteAllBytes(Archive, foreign);
            if (OperatingSystem.IsWindows())
                lockHandle = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            else
                File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return Task.FromResult<string?>(new string('0', 64));
        };
        var extractions = 0;
        provider.ExtractForTests = (_, payload, _, _, _) =>
        {
            extractions++;
            FillGame(payload);
            return Task.CompletedTask;
        };

        try
        {
            var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, null, provider);

            // Dyskryminator działa tylko, gdy odrzucony plik przetrwał sprzątanie (root pomija prawa katalogu).
            Assert.NotNull(rejectedTemp);
            if (!File.Exists(rejectedTemp))
            {
                Assert.Skip("Środowisko pozwoliło usunąć odrzucony plik, odmowy nie da się wymusić.");
                return;
            }

            Assert.False(result.Success, Failure(result, log));
            Assert.Equal(0, extractions);
            Assert.Equal(foreign, File.ReadAllBytes(Archive));
        }
        finally
        {
            lockHandle?.Dispose();
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_RetryAfterOwnPublishedArchiveFails_DownloadsFreshBytes()
    {
        Directory.CreateDirectory(_root);
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        var downloads = new[] { RandomBytes(1500), RandomBytes(1600) };
        var downloadCount = 0;
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            var bytes = downloads[downloadCount++];
            File.WriteAllBytes(tempPath, bytes);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(bytes));
        };
        var extracted = new List<(string Source, string Hash)>();
        provider.ExtractForTests = (source, payload, _, _, _) =>
        {
            extracted.Add((source, Sha256Verifier.ComputeHex(File.ReadAllBytes(source))));
            if (extracted.Count == 1)
                throw new InvalidOperationException("symulowany błąd rozpakowywania");
            FillGame(payload);
            return Task.CompletedTask;
        };
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(true) };

        var (result, log) = await InvokeAsync(callbacks, CancellationToken.None, null, provider);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(2, downloadCount);
        // Pierwsza próba rozpakowała archiwum opublikowane przez tę operację; ponowienie nie wraca do tych bajtów.
        Assert.Equal(Archive, extracted[0].Source);
        Assert.Equal(Sha256Verifier.ComputeHex(downloads[0]), extracted[0].Hash);
        Assert.Equal(Sha256Verifier.ComputeHex(downloads[1]), extracted[1].Hash);
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_RetryAfterPrivateCopyFails_DownloadsFresh_InsteadOfForeignShared()
    {
        Directory.CreateDirectory(_root);
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        var foreign = RandomBytes(1200);
        var downloads = new[] { RandomBytes(1500), RandomBytes(1600) };
        var downloadCount = 0;
        var leftoversAtSecondDownload = -1;
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            if (downloadCount == 1)
                leftoversAtSecondDownload = Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly).Length;
            var bytes = downloads[downloadCount++];
            File.WriteAllBytes(tempPath, bytes);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(bytes));
        };
        // Pierwsza publikacja przegrywa z obcym plikiem, więc pierwsza ekstrakcja dotyczy prywatnej kopii.
        provider.BeforeArchivePublishForTests = path =>
        {
            if (!File.Exists(path))
                File.WriteAllBytes(path, foreign);
        };
        var extracted = new List<(string Source, string Hash)>();
        provider.ExtractForTests = (source, payload, _, _, _) =>
        {
            extracted.Add((source, Sha256Verifier.ComputeHex(File.ReadAllBytes(source))));
            if (extracted.Count == 1)
                throw new InvalidOperationException("symulowany błąd rozpakowywania");
            FillGame(payload);
            return Task.CompletedTask;
        };
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(true) };

        var (result, log) = await InvokeAsync(callbacks, CancellationToken.None, null, provider);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(2, downloadCount);
        Assert.NotEqual(Archive, extracted[0].Source);
        // Błąd prywatnej kopii nie przenosi decyzji na obcy wspólny plik: ponowienie pobiera świeże bajty.
        Assert.Equal(Sha256Verifier.ComputeHex(downloads[1]), extracted[1].Hash);
        // Zakończona, nieudana prywatna kopia jest usunięta przed kolejnym pobraniem.
        Assert.Equal(0, leftoversAtSecondDownload);
        Assert.Equal(foreign, File.ReadAllBytes(Archive));
    }

    [Theory(Timeout = 60000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fallback_NewInstallAfterDeclinedRetry_DownloadsFresh_WhenSharedArchiveStillFailed(bool canAskUser)
    {
        Directory.CreateDirectory(_root);
        var broken = RandomBytes(1200);
        File.WriteAllBytes(Archive, broken);
        // Odmowa ponowienia albo brak możliwości zapytania użytkownika: oba zapisują rekord błędu.
        var declining = canAskUser
            ? new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(false) }
            : new ModManagerUserCallbacks();
        var first = new SteamVanillaProvider(ConfigurationFor(null));
        first.ExtractForTests = (_, _, _, _, _) => throw new InvalidOperationException("symulowany błąd rozpakowywania");

        var (failed, _) = await InvokeAsync(declining, CancellationToken.None, null, first);
        Assert.False(failed.Success);
        Assert.Equal(broken, File.ReadAllBytes(Archive));

        // Nowa instalacja (nowy provider, brak stanu w pamięci) nie wraca do bajtów, które już zawiodły.
        var fresh = RandomBytes(1500);
        var downloads = 0;
        var second = new SteamVanillaProvider(ConfigurationFor(null));
        second.DownloadArchiveForTests = (tempPath, _) =>
        {
            downloads++;
            File.WriteAllBytes(tempPath, fresh);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(fresh));
        };
        var extractedHashes = new List<string>();
        second.ExtractForTests = (source, payload, _, _, _) =>
        {
            extractedHashes.Add(Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            FillGame(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, null, second);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(1, downloads);
        Assert.Equal(Sha256Verifier.ComputeHex(fresh), Assert.Single(extractedHashes));
        // Wspólne archiwum nie jest usuwane bezwarunkowo.
        Assert.Equal(broken, File.ReadAllBytes(Archive));
    }

    [Fact]
    public async Task Fallback_EmptyFailedRecord_ForcesFreshDownload_EvenWhenArchiveIsReadable()
    {
        Directory.CreateDirectory(_root);
        var shared = RandomBytes(1200);
        File.WriteAllBytes(Archive, shared);
        // Pusty rekord: przy poprzednim błędzie hasha nie dało się policzyć.
        File.WriteAllText(VanillaCacheService.GetFailedArchiveRecordPath(_root, "test"), string.Empty);
        var fresh = RandomBytes(1500);
        var downloads = 0;
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            downloads++;
            File.WriteAllBytes(tempPath, fresh);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(fresh));
        };
        var extractedHashes = new List<string>();
        provider.ExtractForTests = (source, payload, _, _, _) =>
        {
            extractedHashes.Add(Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            FillGame(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, null, provider);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(1, downloads);
        Assert.Equal(Sha256Verifier.ComputeHex(fresh), Assert.Single(extractedHashes));
        Assert.Equal(shared, File.ReadAllBytes(Archive));
    }

    [Theory(Timeout = 60000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fallback_ArchiveWithoutGameFiles_UsesRetryHandling(bool userRetries)
    {
        Directory.CreateDirectory(_root);
        var broken = RandomBytes(1200);
        File.WriteAllBytes(Archive, broken);
        var fresh = RandomBytes(1500);
        var downloads = 0;
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            downloads++;
            File.WriteAllBytes(tempPath, fresh);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(fresh));
        };
        var extractions = 0;
        provider.ExtractForTests = (_, payload, _, _, _) =>
        {
            // Pierwsze archiwum rozpakowuje się bez wyjątku, ale bez plików gry.
            Directory.CreateDirectory(payload);
            if (++extractions > 1)
                FillGame(payload);
            return Task.CompletedTask;
        };
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(userRetries); }
        };

        var (result, log) = await InvokeAsync(callbacks, CancellationToken.None, null, provider);

        Assert.Equal(1, prompts);
        Assert.Equal(broken, File.ReadAllBytes(Archive));
        var record = VanillaCacheService.GetFailedArchiveRecordPath(_root, "test");
        if (userRetries)
        {
            Assert.True(result.Success, Failure(result, log));
            Assert.Equal(1, downloads);
        }
        else
        {
            Assert.False(result.Success);
            Assert.Equal(0, downloads);
            Assert.Equal(Sha256Verifier.ComputeHex(broken), File.ReadAllText(record), ignoreCase: true);
        }
    }

    [Fact]
    public async Task Fallback_UnreadableFailedRecord_ForcesFreshDownload()
    {
        Directory.CreateDirectory(_root);
        var shared = RandomBytes(1200);
        File.WriteAllBytes(Archive, shared);
        var record = VanillaCacheService.GetFailedArchiveRecordPath(_root, "test");
        File.WriteAllText(record, Sha256Verifier.ComputeHex(RandomBytes(10)));
        FileStream? lockHandle = null;
        if (OperatingSystem.IsWindows())
            lockHandle = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.None);
        else
            File.SetUnixFileMode(record, UnixFileMode.None);
        try
        {
            if (!OperatingSystem.IsWindows() && CanRead(record))
            {
                Assert.Skip("Środowisko (np. root) pozwala czytać plik bez praw, nieczytelnego rekordu nie da się wymusić.");
                return;
            }

            var fresh = RandomBytes(1500);
            var downloads = 0;
            var provider = new SteamVanillaProvider(ConfigurationFor(null));
            provider.DownloadArchiveForTests = (tempPath, _) =>
            {
                downloads++;
                File.WriteAllBytes(tempPath, fresh);
                return Task.FromResult<string?>(Sha256Verifier.ComputeHex(fresh));
            };
            var extractedHashes = new List<string>();
            provider.ExtractForTests = (source, payload, _, _, _) =>
            {
                extractedHashes.Add(Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
                FillGame(payload);
                return Task.CompletedTask;
            };

            var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, null, provider);

            // Rekord istnieje, ale nie da się go odczytać: nie traktujemy tego jak braku rekordu.
            Assert.True(result.Success, Failure(result, log));
            Assert.Equal(1, downloads);
            Assert.Equal(Sha256Verifier.ComputeHex(fresh), Assert.Single(extractedHashes));
            Assert.Equal(shared, File.ReadAllBytes(Archive));
        }
        finally
        {
            lockHandle?.Dispose();
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(record, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static bool CanRead(string path)
    {
        try
        {
            File.ReadAllText(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [Fact]
    public async Task Fallback_NewInstallAfterDeclinedRetry_ReusesSharedArchive_WhenItChanged()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Archive, RandomBytes(1200));
        var first = new SteamVanillaProvider(ConfigurationFor(null));
        first.ExtractForTests = (_, _, _, _, _) => throw new InvalidOperationException("symulowany błąd rozpakowywania");
        await InvokeAsync(new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(false) }, CancellationToken.None, null, first);

        // Inna operacja podmieniła wspólne archiwum na inne bajty: zapis o błędzie go nie dotyczy.
        var replaced = RandomBytes(1300);
        File.WriteAllBytes(Archive, replaced);
        var second = new SteamVanillaProvider(ConfigurationFor(null));
        var downloads = 0;
        second.DownloadArchiveForTests = (_, _) => { downloads++; return Task.FromResult<string?>(null); };
        var extractedHashes = new List<string>();
        second.ExtractForTests = (source, payload, _, _, _) =>
        {
            extractedHashes.Add(Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            FillGame(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, null, second);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(0, downloads);
        Assert.Equal(Sha256Verifier.ComputeHex(replaced), Assert.Single(extractedHashes));
    }

    [Fact]
    public async Task Fallback_CancelDuringExtractionError_ThrowsWithoutRetryPrompt()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Archive, RandomBytes(1200));
        using var cts = new CancellationTokenSource();
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        provider.ExtractForTests = (_, _, _, _, _) =>
        {
            // Zwykły błąd ekstraktora w chwili, gdy użytkownik już anulował.
            cts.Cancel();
            throw new InvalidOperationException("symulowany błąd rozpakowywania");
        };
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(callbacks, cts.Token, null, provider));
        Assert.Equal(0, prompts);
    }

    [Fact]
    public async Task Fallback_CancelBeforeArchivePublish_DoesNotPublish()
    {
        var archiveBytes = CreateSevenZip();
        using var server = new SingleResponseHttpServer(archiveBytes, DownloadPath);
        using var cts = new CancellationTokenSource();
        var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(server.Url)));
        provider.BeforeArchivePublishForTests = _ => cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(new ModManagerUserCallbacks(), cts.Token, ApiBaseUrlOf(server.Url), provider));
        Assert.False(File.Exists(Archive));
    }

    [Fact]
    public async Task Fallback_DownloadPublishCollidesWithWinner_KeepsWinnerBytes()
    {
        var archiveBytes = CreateSevenZip();
        var sha = Sha256Verifier.ComputeHex(archiveBytes);
        using var server = new SingleResponseHttpServer(
            archiveBytes, DownloadPath, new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(server.Url)));
        // Świeże, kompletne pobranie (nagłówkowy hash zgodny) zapisane tymczasowo — padnie tylko publikacja.
        var own = CreateSevenZip();
        var ownSha = Sha256Verifier.ComputeHex(own);
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            File.WriteAllBytes(tempPath, own);
            return Task.FromResult<string?>(ownSha);
        };
        var extractionSources = new List<string>();
        var extractionHashes = new List<string>();
        var foreign = new byte[1000];
        Random.Shared.NextBytes(foreign);
        foreign[0] = 0x00;

        // Równoległa operacja wygrywa publikację tuż przed publikacją pobrania tego testu.
        provider.BeforeArchivePublishForTests = _ => File.WriteAllBytes(Archive, foreign);
        provider.ExtractForTests = (source, payload, _, _, _) =>
        {
            extractionSources.Add(source);
            extractionHashes.Add(Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            Directory.CreateDirectory(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, ApiBaseUrlOf(server.Url), provider);

        var diagnostics = Failure(result, log);
        Assert.True(File.Exists(Archive), $"Archiwum zniknęło.{Environment.NewLine}{diagnostics}");
        Assert.False(result.Success, diagnostics);
        Assert.Contains(log.Messages, m => m.Contains("Równoległe pobranie opublikowało archiwum", StringComparison.Ordinal));
        // Publikacja przegrała, więc źródłem rozpakowania jest własne zweryfikowane pobranie, nie zwycięzca.
        Assert.Equal(ownSha, Assert.Single(extractionHashes));
        Assert.NotEqual(Archive, Assert.Single(extractionSources));
        Assert.Equal(foreign, File.ReadAllBytes(Archive));
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_RetryAfterExtractionError_UsesFreshDownloadWithoutOverwritingExistingArchive()
    {
        Directory.CreateDirectory(_root);
        var original = new byte[1000];
        Random.Shared.NextBytes(original);
        original[0] = 0x00;
        File.WriteAllBytes(Archive, original);
        var fresh = CreateSevenZip();
        Random.Shared.NextBytes(fresh);
        Assert.True(fresh.Length >= 1000);
        using var server = new SingleResponseHttpServer(fresh, DownloadPath);
        var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(server.Url)));        // Własna treść pobrania: publikacja musi przegrać z istniejącym plikiem, ale bajty
        // własnego zweryfikowanego pobrania nadal trafiają do rozpakowania.
        var own = new byte[1500];
        Random.Shared.NextBytes(own);
        var ownSha = Sha256Verifier.ComputeHex(own);
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            File.WriteAllBytes(tempPath, own);
            return Task.FromResult<string?>(ownSha);
        };

        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); }
        };

        var attempts = 0;
        // Wywołanie produkcyjne honoruje anulowanie przed rozpakowaniem; szew testowy tylko je rejestruje.
        var extractionToken = CancellationToken.None;
        provider.ExtractForTests = (source, payload, _, _, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                throw new InvalidOperationException("symulowany błąd rozpakowywania");

            // Druga próba musi dostać ukończone, zweryfikowane pobranie tej operacji — nie stare archiwum —
            // i otrzymać nieanulowany token; kontrolę przed rozpakowaniem honoruje też szew.
            Assert.NotEqual(Archive, source);
            Assert.Equal(ownSha, Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            extractionToken = ct;
            FillGame(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(callbacks, TestContext.Current.CancellationToken, ApiBaseUrlOf(server.Url), provider);

        var diagnostics = Failure(result, log);
        Assert.False(extractionToken.IsCancellationRequested);
        Assert.True(result.Success, diagnostics);
        Assert.Equal(VanillaAcquireSource.Fallback7z, result.Source);
        Assert.Equal(1, prompts);
        Assert.Equal(2, attempts);
        Assert.Contains(log.Messages, m => m.Contains("rozpakowuję własne zweryfikowane pobranie", StringComparison.Ordinal));
        // Dyskryminator: istniejące archiwum zostaje nietknięte (ani usunięte, ani nadpisane).
        Assert.Equal(original, File.ReadAllBytes(Archive));
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_TwoParallelRetries_OnOneInstance_StayIsolated()
    {
        var rootA = Path.Combine(_root, "A");
        var rootB = Path.Combine(_root, "B");
        Directory.CreateDirectory(Path.GetDirectoryName(VanillaCacheService.GetArchivePath(rootA, "a"))!);
        Directory.CreateDirectory(Path.GetDirectoryName(VanillaCacheService.GetArchivePath(rootB, "b"))!);

        var initialA = new byte[1200];
        Random.Shared.NextBytes(initialA);
        var initialB = new byte[1400];
        Random.Shared.NextBytes(initialB);
        File.WriteAllBytes(VanillaCacheService.GetArchivePath(rootA, "a"), initialA);
        File.WriteAllBytes(VanillaCacheService.GetArchivePath(rootB, "b"), initialB);

        var freshA = CreateSevenZip();
        var freshB = CreateSevenZip();
        Assert.NotEqual(Sha256Verifier.ComputeHex(freshA), Sha256Verifier.ComputeHex(freshB));

        // Jedna instancja providera obsługuje obie operacje — wspólny jest tylko kod, nie ścieżki.
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        // Realne nakładanie: każda pierwsza ekstrakcja odsłania się i czeka, aż druga też jest w środku.
        // Bez drugiej strony czekanie kończy się po 30 s błędem — test nigdy nie przechodzi na fałszywym szwie.
        var bothInside = new CountdownEvent(2);
        var firstsEntered = 0;
        var extractionSources = new System.Collections.Concurrent.ConcurrentBag<string>();
        var retryBytesError = new System.Collections.Concurrent.ConcurrentQueue<string>();
        provider.ExtractForTests = async (source, payload, _, _, _) =>
        {
            extractionSources.Add(source);
            if (Interlocked.Increment(ref firstsEntered) <= 2)
            {
                bothInside.Signal();
                // Czekanie blokuje wątek roboczy operacji, więc obie są w ekstrakcji jednocześnie.
                // Wynik zapisujemy zamiast rzucać: wyjątek w lambdzie szwu zostałby w produkcji połknięty.
                if (!await Task.Run(() => bothInside.Wait(TimeSpan.FromSeconds(30))))
                    retryBytesError.Enqueue("Druga operacja nie weszła do rozpakowania równolegle.");
                throw new InvalidOperationException("symulowany błąd rozpakowywania");
            }

            // Retry musi rozpakować świeże bajty właściwej operacji, nie drugiej ani starej. Błąd zapisujemy
            // na głównym wątku: wyjątek w lambdzie szwu byłby w produkcji logowany jako błąd rozpakowywania.
            var hash = Sha256Verifier.ComputeHex(File.ReadAllBytes(source));
            var expected = source.Contains(rootA, StringComparison.OrdinalIgnoreCase) ? freshA : freshB;
            if (hash != Sha256Verifier.ComputeHex(expected))
                retryBytesError.Enqueue($"Retry rozpakował nieświeże lub mieszane bajty: {source}");
            FillGame(payload);
        };
        // Oba retry publikują własne pobranie, ale publikacja nigdy nie nadpisuje początkowego archiwum,
        // więc oba są kolizją i rozpakowują własne prywatne pobranie. Świeże bajty wybieramy po katalogu.
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            var bytes = tempPath.Contains(rootA, StringComparison.OrdinalIgnoreCase) ? freshA : freshB;
            File.WriteAllBytes(tempPath, bytes);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(bytes));
        };

        var retriesReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = async (_, _) =>
            {
                if (Interlocked.Increment(ref prompts) == 2)
                    retriesReady.TrySetResult();
                await retriesReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return true;
            }
        };

        // Osobne wątki: wywołanie refleksyjne jest synchroniczne do pierwszego await, więc
        // bez tego druga operacja zaczyna się dopiero po zakończeniu pierwszej.
        var first = Task.Run(() => InvokeAsync(callbacks, TestContext.Current.CancellationToken, null, provider, rootA, "a"));
        var second = Task.Run(() => InvokeAsync(callbacks, TestContext.Current.CancellationToken, null, provider, rootB, "b"));
        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(45));

        var diagnostics = $"{Failure(results[0].Result, results[0].Log)}{Environment.NewLine}{Failure(results[1].Result, results[1].Log)}";
        Assert.True(results[0].Result.Success, diagnostics);
        Assert.True(results[1].Result.Success, diagnostics);
        // Świeże bajty muszą pasować do właściwej operacji (błąd sprawdzany tutaj, nie w lambdzie szwu).
        Assert.Empty(retryBytesError);
        // Dokładnie dwie pierwsze ekstrakcje (po jednej na operację) i dwie retry — po jednej na operację.
        var extractions = extractionSources.ToArray();
        Assert.Equal(4, extractions.Length);
        Assert.Single(extractions, s => s.EndsWith("a.7z", StringComparison.OrdinalIgnoreCase) && !s.Contains(".download"));
        Assert.Single(extractions, s => s.EndsWith("b.7z", StringComparison.OrdinalIgnoreCase) && !s.Contains(".download"));
        Assert.Single(extractions, s => s.Contains(rootA, StringComparison.OrdinalIgnoreCase) && s.Contains(".download"));
        Assert.Single(extractions, s => s.Contains(rootB, StringComparison.OrdinalIgnoreCase) && s.Contains(".download"));
        Assert.Equal(2, Volatile.Read(ref prompts));
        // Każda operacja utworzyła własny szkielet gry w cache.
        Assert.True(File.Exists(Path.Combine(VanillaCacheService.GetExtractedPath(rootA, "a"), "Among Us.exe")), diagnostics);
        Assert.True(File.Exists(Path.Combine(VanillaCacheService.GetExtractedPath(rootB, "b"), "Among Us.exe")), diagnostics);
        // Początkowe archiwa nietknięte przez rozpakowanie ani publikację świeżych pobrań.
        Assert.Equal(initialA, File.ReadAllBytes(VanillaCacheService.GetArchivePath(rootA, "a")));
        Assert.Equal(initialB, File.ReadAllBytes(VanillaCacheService.GetArchivePath(rootB, "b")));
    }

    private async Task<(VanillaAcquireResult Result, RecordingDiagnosticsOutput Log)> InvokeAsync(
        ModManagerUserCallbacks callbacks,
        CancellationToken ct = default,
        string? apiBaseUrl = null,
        SteamVanillaProvider? provider = null,
        string? vanillaRoot = null,
        string storageVersion = "test",
        IProgressReporter? progress = null)
    {
        // Pobieranie kick-offu testu kolizji: archivePath musi nie istnieć w momencie startu dwóch operacji,
        // więc katalogi wspólne zakładamy wcześniej tam, gdzie to potrzebne.
        provider ??= new SteamVanillaProvider(ConfigurationFor(apiBaseUrl));
        var root = vanillaRoot ?? _root;
        var log = new RecordingDiagnosticsOutput();
        var target = Path.Combine(_root, Guid.NewGuid().ToString("N"), "target");
        var method = typeof(SteamVanillaProvider).GetMethod(
            "AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "test", storageVersion, root, VanillaCacheService.GetExtractedPath(root, storageVersion), target, null,
            progress ?? new ProgressReporter(), log, callbacks, ct, null, false
        })!;

        return (await task, log);
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static void FillGame(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "Among Us_Data"));
        File.WriteAllText(Path.Combine(directory, "Among Us.exe"), "game");
    }

    private static string Failure(VanillaAcquireResult result, RecordingDiagnosticsOutput log) =>
        $"{result.ErrorMessage}{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}";

    private static string ApiBaseUrlOf(string url) =>
        url[..url.LastIndexOf(DownloadPath, StringComparison.Ordinal)];

    private static IConfiguration ConfigurationFor(string? apiBaseUrl) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = apiBaseUrl ?? "http://127.0.0.1:1/api/v2"
            })
            .Build();

    /// <summary>Prawdziwe archiwum 7z (>= 1000 B) — kontrola rozmiaru providera.</summary>
    private static byte[] CreateSevenZip()
    {
        using var ms = new MemoryStream();
        using (var writer = SharpCompress.Writers.WriterFactory.OpenWriter(
                   ms, SharpCompress.Common.ArchiveType.SevenZip,
                   new SharpCompress.Writers.WriterOptions(SharpCompress.Common.CompressionType.LZMA)))
        {
            for (var i = 0; i < 40; i++)
            {
                using var payload = new MemoryStream(Encoding.UTF8.GetBytes(new string((char)('a' + i % 26), 2000)));
                writer.Write($"f{i}.txt", payload, DateTime.UtcNow);
            }
        }

        return ms.ToArray();
    }

    /// <summary>Serwer HTTP: nagłówki + N bajtów treści, potem cisza aż do dispose.</summary>
    private sealed class StallAfterBytesServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serverTask;
        private readonly int _bytes;

        public StallAfterBytesServer(int bytes)
        {
            _bytes = bytes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _serverTask = Task.Run(ServeAsync);
        }

        public string BaseUrl { get; }

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                await using var stream = client.GetStream();
                var buffer = new byte[4096];
                _ = await stream.ReadAsync(buffer, _cts.Token);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: 100000\r\n" +
                    "Connection: close\r\n\r\n"), _cts.Token);
                await stream.WriteAsync(new byte[_bytes], _cts.Token);
                await Task.Delay(Timeout.Infinite, _cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _serverTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
            _cts.Dispose();
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            // Porzucony staging/pliki z równoległych operacji mogą być chwilę zajęte — nie wywracaj sprzątania.
            System.Diagnostics.Debug.WriteLine($"[SteamVanillaProviderDownloadIsolationTests] Sprzątanie: {ex.Message}");
        }
    }

    private sealed class ProgressReporter(Action<int, string?>? onReport = null) : IProgressReporter
    {
        public void Report(int percent, string? message = null) => onReport?.Invoke(percent, message);
    }
}
