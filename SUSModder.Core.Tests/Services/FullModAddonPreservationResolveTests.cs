using System.Net;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

public class FullModAddonPreservationResolveTests
{
    [Theory]
    [InlineData(200, "{\"data\":{\"version\":\"1.2.3\",\"isCurrent\":false,\"variants\":[]}}", true)]
    [InlineData(200, "{\"data\":null}", false)]
    [InlineData(500, "", false)]
    public async Task RestoreUsesOnlyResolvedRelease(int status, string body, bool matched)
    {
        var handler = new Handler(status, body);
        var log = new RecordingDiagnosticsOutput();
        var resolver = new DllReleaseResolver(new SUSModderApiClient(new ConfigurationBuilder().Build(), log, new HttpClient(handler)));
        var dll = new ModConfiguration { Id = 5, ModType = "dll", ModName = "DLL", ModVersion = "9.0" };
        ModConfiguration? installed = null;
        var service = new FullModAddonPreservationService(() => new List<ModConfiguration> { dll },
            (config, _, _) => { installed = config; return Task.FromResult<string?>("installed"); }, log, resolver);
        var snapshot = new FullModAddonSnapshot { DllAddons = new[] { new PreservedDllAddon { ModId = 5, ModName = "DLL", ModVersion = "2.0" } } };
        var result = await service.RestoreToFullModAsync(new ModConfiguration { AmongVersion = "2026.1" }, snapshot, "steam");
        Assert.Contains("amongVersion=2026.1", handler.Uri!.Query);
        Assert.Contains("installedVersion=2.0", handler.Uri.Query);
        Assert.Equal(matched, installed != null);
        if (matched) Assert.Equal("1.2.3", installed!.ModVersion);
        else Assert.NotEqual(DllRestoreStatus.Restored, Assert.Single(result.Items).Status);
        Assert.Equal("9.0", dll.ModVersion);
    }

    [Theory]
    [InlineData(true, "2024.1")]
    [InlineData(false, "2026.1")]
    public async Task RestoreUsesNewInstallationMapOrInstallingConfiguration(bool hasMap, string expected)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(path);
        try
        {
            if (hasMap)
                await InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap
                {
                    FullMod = new FullModInstallation { ModId = 7, AmongVersion = "2024.1" }
                });
            var handler = new Handler(200, "{\"data\":null}");
            var log = new RecordingDiagnosticsOutput();
            var resolver = new DllReleaseResolver(new SUSModderApiClient(new ConfigurationBuilder().Build(), log, new HttpClient(handler)));
            var service = new FullModAddonPreservationService(() => new List<ModConfiguration> { new() { Id = 5, ModType = "dll" } },
                (_, _, _) => Task.FromResult<string?>(null), log, resolver);
            await service.RestoreToFullModAsync(new ModConfiguration { Id = 7, InstallPath = path, AmongVersion = "2026.1" },
                new FullModAddonSnapshot { DllAddons = new[] { new PreservedDllAddon { ModId = 5 } } }, "steam");
            Assert.Contains("amongVersion=" + expected, handler.Uri!.Query);
        }
        finally { Directory.Delete(path, true); }
    }

    private sealed class Handler(int status, string body) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) });
        }
    }
}
