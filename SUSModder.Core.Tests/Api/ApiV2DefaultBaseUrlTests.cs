using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Api;

/// <summary>
/// SUS-35: pięć miejsc liczy domyślny adres API v2 z jednej wewnętrznej stałej.
/// Fallback obowiązuje tylko przy braku klucza (null); jawna wartość jest przepisywana bez zmian.
/// </summary>
public class ApiV2DefaultBaseUrlTests
{
    private const string ExpectedDefault = "https://susmodder.app/api/v2";

    [Fact]
    public void Default_PreservesOriginalLiteral()
    {
        // Strażnik: wartość fallbacku nie może się różnić od poprzedniego literału.
        Assert.Equal(ExpectedDefault, ApiV2Defaults.BaseUrl);
    }

    [Theory]
    [InlineData(null, ExpectedDefault)]
    [InlineData("", "")]
    [InlineData("https://custom.test/v2", "https://custom.test/v2")]
    [InlineData("https://custom.test/v2/", "https://custom.test/v2")]
    public void ApiClient_UsesConfiguredValueElseDefault(string? configured, string expectedBaseUrl)
    {
        using var handler = new FakeHttpMessageHandler(_ =>
            FakeHttpMessageHandler.Json(System.Net.HttpStatusCode.OK, "{}"));
        var config = BuildConfiguration(configured);
        using var api = new SUSModderApiClient(config, new Mock<IDiagnosticsOutput>().Object, new HttpClient(handler));

        Assert.Equal(expectedBaseUrl, api.BaseUrl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CdnResolver_FallsBackToDefault_WhenApiBaseMissing(string? apiV2BaseUrl)
    {
        var resolved = CdnAssetUrlResolver.Resolve("/api/v2/downloads/x", apiV2BaseUrl!);

        Assert.Equal($"{ExpectedDefault}/downloads/x", resolved);
    }

    [Fact]
    public void CdnResolver_UsesConfiguredApiBase_WhenProvided()
    {
        var resolved = CdnAssetUrlResolver.Resolve("/api/v2/downloads/x", "https://custom.test/v2/");

        Assert.Equal("https://custom.test/v2/downloads/x", resolved);
    }

    private static IConfiguration BuildConfiguration(string? apiV2BaseUrl) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = apiV2BaseUrl
            })
            .Build();
}
