using System.Net;
using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Api;

public class UserAgentTests
{
    [Fact]
    public async Task SendAsync_UserAgentIsNotHardcodedThreeZero()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ApiV2BaseUrl"] = "https://example.test/v2" })
            .Build();
        using var api = new SUSModderApiClient(configuration, new Mock<IDiagnosticsOutput>().Object, new HttpClient(handler));

        using var _ = await api.SendAsync(
            new SusModderApiRequest { Method = HttpMethod.Get, RelativePath = "x" },
            TestContext.Current.CancellationToken);

        var ua = handler.LastRequest.GetHeader("User-Agent");
        Assert.StartsWith("SUSModder/", ua);
        Assert.NotEqual("SUSModder/3.0", ua);
    }
}

public class SupportProblemLengthTests
{
    [Fact]
    public void MinProblemLength_MatchesBackendAndUiTexts()
    {
        // Backend (support.js Joi min(20)) i teksty pl/en "min. 20 znaków" wymagają 20.
        Assert.Equal(20, SUSModder.Core.Api.Support.SupportDiagnosticContextBuilder.MinProblemLength);
    }
}
