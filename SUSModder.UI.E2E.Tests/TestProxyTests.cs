using System.Net;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Samo TestProxy (bez UI): tunel działa, a tryb awarii odcina także połączenia z puli.</summary>
[Trait("Area", "Install")]
public class TestProxyTests
{
    [Fact]
    public async Task Tunnels_ThenFailingCutsPooledConnection()
    {
        using var proxy = new TestProxy();
        using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy(proxy.Url) });

        var ok = await client.GetAsync("https://susmodder.app/", TestContext.Current.CancellationToken);
        Assert.True((int)ok.StatusCode < 500, $"through proxy: {ok.StatusCode}");
        Assert.Equal(1, proxy.Tunnels);

        proxy.Failing = true;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync("https://susmodder.app/", TestContext.Current.CancellationToken));
        Assert.True(proxy.Rejected > 0);
    }
}
