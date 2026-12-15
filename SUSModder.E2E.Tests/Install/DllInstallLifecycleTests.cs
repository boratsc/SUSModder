using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;

namespace SUSModder.E2E.Tests.Install;

/// <summary>
/// SUS-64 (DLL): pełny cykl instalacji DLL na atrapie instalacji moda (BepInEx\plugins + Installation Map) z prawdziwym
/// katalogiem i CDN: instalacja, aktualizacja nad starym plikiem, odrzucenie podmienionej treści (SHA256), odinstalowanie.
/// Bez gry i bez Steam/Epic: dotyka wyłącznie katalogu testowego.
/// </summary>
public sealed class DllInstallLifecycleTests : IDisposable
{
    private readonly E2ETestContext _ctx = new("dll-lifecycle");
    private readonly E2EDiagnosticsOutput _log = new();
    private readonly ISUSModderApiClient _client;

    public DllInstallLifecycleTests()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2" })
            .Build();
        _client = new SUSModderApiClient(config, _log);
        SUSModderApiClientProvider.SetDefault(_client);
    }

    public void Dispose()
    {
        _client.Dispose();
        _ctx.Dispose();
        SUSModderApiClientProvider.ResetForTests();
    }

    private async Task<ModConfiguration?> FirstDownloadableDllAsync(HashSet<int>? exclude = null)
    {
        var catalog = await _client.GetCatalogAsync(new() { Limit = 200 }, cancellationToken: TestContext.Current.CancellationToken);
        foreach (var mod in catalog.Data!.Where(m => m.Type.Equals("dll", StringComparison.OrdinalIgnoreCase)))
        {
            if (exclude?.Contains(mod.Id) == true) continue;
            var cfg = new ModConfiguration
            {
                Id = mod.Id, ModName = mod.Name, ModVersion = mod.CurrentVersion, ModType = "dll",
                GitHubRepoOrLink = mod.GitHubProjectUrl ?? string.Empty,
            };
            var res = await ModDownloadUrlBuilder.ResolveWithHashAsync(cfg, "steam", TestContext.Current.CancellationToken);
            if (string.IsNullOrWhiteSpace(res.Url) || string.IsNullOrWhiteSpace(res.ExpectedSha256)) continue;
            // CrowdedMod 2.12.0 ma 404 po stronie backendu (znany błąd danych): pomijamy mody bez działającego pobrania.
            using var http = new HttpClient();
            using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, res.Url), TestContext.Current.CancellationToken);
            if (head.IsSuccessStatusCode) return cfg;
        }
        return null;
    }

    private async Task<ModConfiguration> CreateFakeFullModAsync()
    {
        var path = _ctx.GetInstallPath("FakeFullMod");
        Directory.CreateDirectory(Path.Combine(path, "BepInEx", "plugins"));
        var target = new ModConfiguration { Id = 9999, ModName = "FakeFullMod", ModType = "full", ModVersion = "1.0.0", InstallPath = path };
        await InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap
        {
            Platform = "steam",
            FullMod = new FullModInstallation { ModId = target.Id, ModName = target.ModName, ModVersion = "1.0.0", InstallPath = path },
            InstalledDlls = new List<DllModInstallation>(),
        });
        return target;
    }

    private static string DllPath(ModConfiguration target, ModConfiguration dll) =>
        Path.Combine(target.InstallPath!, "BepInEx", "plugins", ModDownloadUrlBuilder.GetDllFileName(dll, "steam"));

    [Fact]
    public async Task InstallUpdateUninstall_RealDll_OnFakeInstall()
    {
        var dll = await FirstDownloadableDllAsync();
        Assert.NotNull(dll);
        var target = await CreateFakeFullModAsync();
        var expected = (await ModDownloadUrlBuilder.ResolveWithHashAsync(dll, "steam", TestContext.Current.CancellationToken)).ExpectedSha256!;
        var service = new DllModificationService(new ConfigService(), _log);
        var path = DllPath(target, dll);

        // 1. instalacja
        Assert.Equal(path, await service.InstallDllToModAsync(dll, target, "steam"));
        Assert.True(service.IsDllInstalledInMod(dll, target, "steam"));
        Assert.Equal(expected, await Sha256Verifier.ComputeFileHexAsync(path, TestContext.Current.CancellationToken), ignoreCase: true);
        var map = await InstallationMapManager.LoadInstallationMapAsync(target.InstallPath!);
        Assert.Single(map!.InstalledDlls, d => d.ModId == dll.Id);

        // 2. aktualizacja nad starym plikiem (symulacja starszej wersji): plik wymieniony, mapa bez duplikatu, bez śmieci
        File.WriteAllText(path, "stary plik");
        Assert.Equal(path, await service.InstallDllToModAsync(dll, target, "steam"));
        Assert.Equal(expected, await Sha256Verifier.ComputeFileHexAsync(path, TestContext.Current.CancellationToken), ignoreCase: true);
        map = await InstallationMapManager.LoadInstallationMapAsync(target.InstallPath!);
        var entry = Assert.Single(map!.InstalledDlls, d => d.ModId == dll.Id);
        Assert.Equal(dll.ModVersion, entry.ModVersion);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp").Concat(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.bak")));

        // 3. odinstalowanie
        Assert.True(await service.UninstallDllFromModAsync(dll, target, "steam"));
        Assert.False(File.Exists(path));
        map = await InstallationMapManager.LoadInstallationMapAsync(target.InstallPath!);
        Assert.DoesNotContain(map!.InstalledDlls, d => d.ModId == dll.Id);
    }

    [Fact]
    public async Task Install_TamperedDownload_KeepsOldDllAndReportsHashMismatch()
    {
        var dll = await FirstDownloadableDllAsync();
        Assert.NotNull(dll);
        var target = await CreateFakeFullModAsync();
        var path = DllPath(target, dll);
        File.WriteAllText(path, "dobry stary plik");

        using var http = new HttpClient(new FixedBytesHandler([0x4D, 0x5A, 1, 2, 3]));
        var service = new DllModificationService(new ConfigService(), _log, http);

        Assert.Null(await service.InstallDllToModAsync(dll, target, "steam"));
        Assert.Equal(DownloadVerificationCodes.HashMismatch, service.LastFailureCode);
        Assert.Equal("dobry stary plik", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    private sealed class FixedBytesHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
