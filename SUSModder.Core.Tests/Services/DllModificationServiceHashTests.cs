using System.Net;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-71: instalacja moda DLL weryfikuje SHA256 podane przez katalog.</summary>
public class DllModificationServiceHashTests
{
    private static readonly byte[] Body = { 1, 2, 3 };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallDll_VerifiesCatalogSha256(bool matching)
    {
        using var temp = new TempDirectory();
        var api = new Mock<ISUSModderApiClient>();
        api.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        api.Setup(x => x.GetCatalogModDetailAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = new CatalogModDetailDto
                {
                    Id = 7, CurrentVersion = "1.0.0",
                    Variants = [new CatalogModVariantDto
                    {
                        Platform = "steam", Architecture = "x86", Version = "1.0.0",
                        Sha256 = matching ? Sha256Verifier.ComputeHex(Body) : new string('0', 64)
                    }]
                }
            });
        api.Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns("https://api.example/v2/downloads/mod/7/1.0.0");
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var dll = new ModConfiguration
            {
                Id = 7, ModName = "Alpha", ModType = "dll", ModVersion = "1.0.0",
                GitHubRepoOrLink = "https://example.test/Alpha.dll", DllInstallPath = "plugins"
            };
            var target = new ModConfiguration { ModName = "Full", InstallPath = temp.Path };
            using var http = new HttpClient(new FakeHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) }));
            var service = new DllModificationService(new ConfigService(), new RecordingDiagnosticsOutput(), http);

            var result = await service.InstallDllToModAsync(dll, target, "steam");

            var dllPath = Path.Combine(temp.Path, "BepInEx", "plugins", "Alpha.dll");
            Assert.Equal(matching, result != null);
            Assert.Equal(matching, File.Exists(dllPath));
            Assert.Equal(matching ? null : DownloadVerificationCodes.HashMismatch, service.LastFailureCode);
        }
        finally
        {
            if (previous is null) SUSModderApiClientProvider.ResetForTests();
            else SUSModderApiClientProvider.SetDefault(previous);
        }
    }
}
