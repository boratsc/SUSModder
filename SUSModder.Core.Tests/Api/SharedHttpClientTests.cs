using System.Reflection;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Support;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Api;

/// <summary>SUS-39: instancje bez wstrzykniętego HttpClient dzielą jeden klient (bez wycieku gniazd).</summary>
public class SharedHttpClientTests
{
    private static HttpClient ClientOf(object api) =>
        (HttpClient)api.GetType().GetField("_httpClient", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(api)!;

    // Bez sieci: SendAsync na zwolnionym kliencie rzuca ObjectDisposedException, na żywym InvalidOperationException (względny URI).
    private static bool IsDisposed(HttpClient c)
    {
        try { c.SendAsync(new HttpRequestMessage(HttpMethod.Get, "relative")).GetAwaiter().GetResult(); return false; }
        catch (ObjectDisposedException) { return true; }
        catch (InvalidOperationException) { return false; }
    }

    private static SUSModderApiClient NewApi(HttpClient? http = null) =>
        new(new ConfigurationBuilder().Build(), new NullDiagnosticsOutput(), http);

    [Fact]
    public void InstancesWithoutInjectedClient_ShareSameHttpClient()
    {
        using var a = NewApi();
        using var b = NewApi();
        Assert.Same(ClientOf(a), ClientOf(b));
        Assert.Same(SUSModderApiClient.SharedHttpClient, ClientOf(a));
        Assert.Equal(TimeSpan.FromSeconds(30), SUSModderApiClient.SharedHttpClient.Timeout);
    }

    [Fact]
    public void DisposeOfOneInstance_DoesNotBreakTheOther()
    {
        var a = NewApi();
        using var b = NewApi();
        a.Dispose();
        Assert.False(IsDisposed(ClientOf(b)));
    }

    [Fact]
    public void InjectedClient_IsUsedAndDisposeDoesNotReleaseIt()
    {
        using var injected = new HttpClient();
        var api = NewApi(injected);
        Assert.Same(injected, ClientOf(api));
        api.Dispose();
        Assert.False(IsDisposed(injected));
    }

    [Fact]
    public void SharedHandler_DisablesCookiesAndPoolsConnectionsForFiveMinutes()
    {
        using var handler = SUSModderApiClient.CreateSharedHandler();
        Assert.False(handler.UseCookies);
        Assert.Equal(TimeSpan.FromMinutes(5), handler.PooledConnectionLifetime);
    }

    [Fact]
    public void SupportAssistantClient_UsesTheSameSharedClient()
    {
        using var support = new SupportAssistantClient("https://example.test/v2", new NullDiagnosticsOutput());
        Assert.Same(SUSModderApiClient.SharedHttpClient, ClientOf(support));
    }
}
