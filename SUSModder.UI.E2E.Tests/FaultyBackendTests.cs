using System.Net;
using System.Text.Json.Nodes;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Samo FaultyBackend (bez UI): przepuszcza do backendu, wstrzykuje status, przepisuje JSON.</summary>
[Trait("Area", "Install")]
public class FaultyBackendTests
{
    [Fact]
    public async Task PassThrough_Fail_RewriteJson()
    {
        await using var backend = new FaultyBackend()
            .Fail("meta-500", "catalog-meta", HttpStatusCode.InternalServerError)
            .RewriteJson("detail", r => FaultyBackend.Path(r) == "catalog/1", j => FaultyBackend.ReplaceStrings(j, "Town of Us", "E2E renamed"));
        using var client = new HttpClient();
        var ct = TestContext.Current.CancellationToken;

        var list = await client.GetAsync($"{backend.BaseUrl}/catalog", ct);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.NotEmpty(JsonNode.Parse(await list.Content.ReadAsStringAsync(ct))!["data"]!.AsArray());

        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync($"{backend.BaseUrl}/catalog-meta", ct)).StatusCode);
        Assert.Contains("E2E renamed", await client.GetStringAsync($"{backend.BaseUrl}/catalog/1", ct));
        Assert.Equal(1, backend.Hits["meta-500"]);
        Assert.Equal(1, backend.Hits["detail"]);
    }
}
