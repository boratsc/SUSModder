using System.Reflection;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Diagnostics.Environment;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Storage;
using SUSModder.ViewModels;

namespace SUSModder.Tests.Support;

/// <summary>
/// SUS-50 (partia 3): realistyczne dane dla dialogów z viewmodelem (changelog, miejsce, raport środowiska, Steam QR,
/// presety) bez sieci, dysku użytkownika i DepotDownloadera. Wspólne dla testu renderu i testów zachowania.
/// </summary>
internal static class DialogSamples
{
    private sealed class NullDiagnostics : IDiagnosticsOutput
    {
        public void Write(string line) { }
    }

    /// <summary>Klient API odpowiadający tylko na changelog (pozostałe metody: NotSupportedException).</summary>
    public class ChangelogApi : DispatchProxy
    {
        public List<CatalogChangelogEntryDto> Entries { get; set; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ISUSModderApiClient.GetCatalogChangelogAsync))
                return Task.FromResult(new SusModderApiResult<List<CatalogChangelogEntryDto>> { StatusCode = 200, Data = Entries });
            if (targetMethod?.Name == nameof(IDisposable.Dispose))
                return null;
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private static int _changelogModId = 90_000;

    /// <summary>Viewmodel listy zmian z dwoma wpisami (Markdown, link do release); fallbackLanguage = komunikat o języku.</summary>
    public static ModChangelogViewModel Changelog(string? fallbackLanguage = null)
    {
        var api = DispatchProxy.Create<ISUSModderApiClient, ChangelogApi>();
        ((ChangelogApi)(object)api).Entries = new List<CatalogChangelogEntryDto>
        {
            new()
            {
                Version = "5.2.0", ReleaseName = "Zimowa aktualizacja",
                Body = "## Nowości\n- **Nowa rola** Detektyw\n- poprawki `lobby`\n1. lepsze [ustawienia](https://example.com)",
                ReleaseUrl = "https://github.com/example/mod/releases/5.2.0",
                PublishedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
                FallbackLanguage = fallbackLanguage
            },
            new() { Version = "5.1.3", Body = "Poprawki stabilności i *drobne* zmiany.", PublishedAt = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero) }
        };
        // Osobne id dla każdego viewmodelu: serwis trzyma statyczny cache po id moda.
        var service = new ModChangelogService(api, new NullDiagnostics());
        return new ModChangelogViewModel(service, new FakeLocalizationService(), Interlocked.Increment(ref _changelogModId), "Town of Us", "pl");
    }

    public sealed class StorageBackend : IStorageOverviewBackend
    {
        /// <summary>Gdy ustawione, pomiar czeka na to zadanie (test przerwania).</summary>
        public TaskCompletionSource? Gate { get; init; }
        public CancellationToken LastToken { get; private set; }

        public async Task<StorageCleanupPlan> PlanAsync(StorageCleanupPlanRequest request, CancellationToken cancellationToken)
        {
            LastToken = cancellationToken;
            if (Gate != null)
                await Gate.Task.WaitAsync(cancellationToken);
            return new StorageCleanupPlan
            {
                LibraryRoot = request.LibraryRoot,
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                MeasuredBytes = 3_500_000_000,
                Entries = new[]
                {
                    new StorageCleanupEntry
                    {
                        Id = "installation:tou", Category = StorageCleanupCategory.ModInstallations,
                        Path = Path.Combine(request.LibraryRoot, "TownOfUs"), Eligibility = StorageCleanupEligibility.Protected,
                        ReasonCode = "mod_installation", MeasuredBytes = 2_500_000_000, SizeState = StorageSizeState.Complete
                    },
                    new StorageCleanupEntry
                    {
                        Id = "vanilla_archive:x", Category = StorageCleanupCategory.VanillaArchive,
                        Path = Path.Combine(request.LibraryRoot, "vanilla.7z"), Eligibility = StorageCleanupEligibility.Allowlisted,
                        ReasonCode = "vanilla_archive_redundant", MeasuredBytes = 1_000_000_000, SizeState = StorageSizeState.Complete
                    }
                },
                Categories = new[]
                {
                    new StorageCleanupCategorySummary { Category = StorageCleanupCategory.ModInstallations, EntryCount = 1, MeasuredBytes = 2_500_000_000 },
                    new StorageCleanupCategorySummary { Category = StorageCleanupCategory.VanillaArchive, EntryCount = 1, MeasuredBytes = 1_000_000_000 }
                }
            };
        }
    }

    public static StorageOverviewViewModel Storage(StorageBackend? backend = null) =>
        new(new FakeLocalizationService(), backend ?? new StorageBackend(),
            () => new StorageOverviewScope(Path.GetTempPath(), new[] { Path.Combine(Path.GetTempPath(), "TownOfUs") }, true));

    private static SelfCheckResult R(string id, SelfCheckStatus status, string code, params (string Key, string Value)[] data) =>
        new(id, status, code, data.ToDictionary(x => x.Key, x => x.Value));

    /// <summary>Raport z problemem (na górze), ostrzeżeniem z akcją i pozycjami bez uwag (zwinięte).</summary>
    public static SelfCheckReport EnvironmentReport() => new(DateTimeOffset.UtcNow, new[]
    {
        R("steam.beta", SelfCheckStatus.Warning, "env.steam.beta_nondefault", ("branch", "beta")),
        R("defender.cfa", SelfCheckStatus.Unknown, "env.defender.cfa_unknown"),
        R("firewall.profiles", SelfCheckStatus.Info, "env.firewall.enabled"),
        R("av.thirdparty", SelfCheckStatus.Ok, "env.av.none")
    });

    public static SteamQrDownloadContext SteamContext() => new()
    {
        ExtractedCachePath = Path.Combine(Path.GetTempPath(), "sus50-steam-qr"),
        ManifestId = "123",
        AmongVersion = "2025.1",
        Progress = new NullProgressReporter(),
        Log = new NullDiagnostics()
    };

    /// <summary>Kod QR w postaci znaków blokowych, jak z DepotDownloadera.</summary>
    public static string QrBlock() => string.Join("\n", Enumerable.Range(0, 21).Select(row =>
        new string(Enumerable.Range(0, 42).Select(col => ((row * 7 + col * 3) % 5 < 2) ? '█' : ' ').ToArray())));

    /// <summary>Katalog tymczasowy z plikami presetów .txt (usuń po teście).</summary>
    public static string PresetDirectory(params string[] names)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sus50-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (var name in names)
            File.WriteAllText(Path.Combine(dir, name + ".txt"), "preset");
        return dir;
    }
}
