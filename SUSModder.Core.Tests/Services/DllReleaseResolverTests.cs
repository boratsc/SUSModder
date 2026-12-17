using System.Net;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using Xunit;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

public class DllReleaseResolverTests
{
    [Fact]
    public async Task MatchedPreservesQueryMetadataAndClones()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"version\":\"1.2.3\",\"isCurrent\":false,\"variants\":[]},\"meta\":{\"reason\":\"matched\",\"relation\":\"downgrade\"}}") });
        var client = Create(handler);
        var mod = new ModConfiguration { Id = 5, ModVersion = "2.0", ModName = "Test" };
        var result = await new DllReleaseResolver(client).ResolveAsync(mod, "2026-6-5 +", "steam", "2.0", CancellationToken.None);
        Assert.Equal(DllResolutionKind.Matched, result.Kind);
        Assert.Equal("1.2.3", result.PinnedConfig!.ModVersion);
        Assert.Equal("2.0", mod.ModVersion);
        Assert.Equal("downgrade", result.Relation);
        Assert.Equal("matched", result.Reason);
        Assert.Contains("amongVersion=2026-6-5%20%2B", handler.Uri!.Query);
        Assert.Contains("installedVersion=2.0", handler.Uri.Query);
    }

    [Fact]
    public async Task NullDataIsNotFallback()
    {
        var result = await new DllReleaseResolver(Create(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":null,\"meta\":{\"reason\":\"no_compatible_release\"}}") }))).ResolveAsync(new ModConfiguration { Id = 5 }, null, "epic", null, CancellationToken.None);
        Assert.Equal(DllResolutionKind.NoCompatibleRelease, result.Kind);
        Assert.Null(result.PinnedConfig);
        Assert.Equal("no_compatible_release", result.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailureIsNotFallback(bool throws)
    {
        var handler = new Handler(_ => throws ? throw new HttpRequestException() : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var result = await new DllReleaseResolver(Create(handler)).ResolveAsync(new ModConfiguration { Id = 5 }, null, "steam", null, CancellationToken.None);
        Assert.Equal(DllResolutionKind.ServerUnavailable, result.Kind);
        Assert.Null(result.PinnedConfig);
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new Handler(_ => throw new OperationCanceledException(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DllReleaseResolver(Create(handler)).ResolveAsync(new ModConfiguration { Id = 5 }, null, "steam", null, cts.Token));
    }

    [Fact]
    public async Task ClientSupportsEtags()
    {
        var handler = new Handler(request => { Assert.Equal("\"old\"", request.Headers.IfNoneMatch.ToString()); var response = new HttpResponseMessage(HttpStatusCode.NotModified); response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"new\""); return response; });
        var result = await Create(handler).ResolveDllReleaseAsync(5, null, "steam", null, "\"old\"", TestContext.Current.CancellationToken);
        Assert.True(result.IsNotModified);
        Assert.Equal("\"new\"", result.ETag);
    }

    private static SUSModderApiClient Create(Handler handler) => new(new ConfigurationBuilder().Build(), new RecordingDiagnosticsOutput(), new HttpClient(handler));
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }
}
