using System.Net;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services.Discord;

/// <summary>SUS-72 (SM-COM-470..473): początek logowania Discord. Atrapa HTTP, bez prawdziwego Discorda.</summary>
public class DiscordOAuthServiceStartLoginTests
{
    [Fact]
    public async Task StartLogin_BuildsAuthorizationUrlWithAllRequiredParameters_COM470()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        h.ClairConfigOk("client-123");

        var result = await h.Service.StartLoginAsync();

        var uri = new Uri(result.AuthUrl);
        Assert.Equal("https://discord.com/api/oauth2/authorize", uri.GetLeftPart(UriPartial.Path));
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("client-123", query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("http://127.0.0.1:53124/susmodder/callback", query["redirect_uri"]);
        Assert.Equal("identify guilds", query["scope"]);
        Assert.Equal(result.State, query["state"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(SUSModder.Core.Services.Discord.DiscordOAuthPkce.GenerateCodeChallenge(result.CodeVerifier), query["code_challenge"]);
        Assert.Equal(53124, result.Port);
    }

    [Fact]
    public async Task StartLogin_UsesConfiguredClairBaseUrlAndEndpoint_COM470()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync(clairBase: "https://clair.test/");
        h.ClairConfigOk();

        await h.Service.StartLoginAsync();

        Assert.Equal(1, h.Count(HttpMethod.Get, DiscordOAuthTestHarness.ConfigUrl));
    }

    [Fact]
    public async Task StartLogin_WithoutConfiguredBaseUrl_FallsBackToDefaultAndLogsWarning_COM470()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync(clairBase: null);
        h.Route(HttpMethod.Get, "https://clairbot.app/susmodder/config", HttpStatusCode.OK,
            "{\"ok\":true,\"discord_client_id\":\"cid\"}");

        var result = await h.Service.StartLoginAsync();

        Assert.Contains("client_id=cid", result.AuthUrl);
        Assert.Contains(h.Log.Lines, l => l.Contains("ClairApiBaseUrl not configured"));
    }

    [Fact]
    public async Task StartLogin_EachCallGeneratesNewVerifierAndState_COM470()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        h.ClairConfigOk();

        var a = await h.Service.StartLoginAsync();
        var b = await h.Service.StartLoginAsync();

        Assert.NotEqual(a.CodeVerifier, b.CodeVerifier);
        Assert.NotEqual(a.State, b.State);
    }

    [Theory]
    [InlineData("{\"ok\":true,\"discord_client_id\":\"\"}")]
    [InlineData("{\"ok\":true}")]
    [InlineData("null")]
    public async Task StartLogin_MissingClientId_ThrowsAndBuildsNoUrl_COM471(string body)
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        h.Route(HttpMethod.Get, DiscordOAuthTestHarness.ConfigUrl, HttpStatusCode.OK, body);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.Service.StartLoginAsync());

        Assert.Equal("DiscordAuth.OAuthClientIdUnavailable", ex.Message);
        Assert.Contains(h.Log.Lines, l => l.Contains("StartLoginAsync error"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task StartLogin_HttpErrorFromConfig_ThrowsHttpRequestException_COM472(HttpStatusCode code)
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        h.Route(HttpMethod.Get, DiscordOAuthTestHarness.ConfigUrl, code, "{}");

        await Assert.ThrowsAsync<HttpRequestException>(() => h.Service.StartLoginAsync());
        Assert.Contains(h.Log.Lines, l => l.Contains("StartLoginAsync error"));
    }

    [Fact]
    public async Task StartLogin_LogDoesNotContainVerifierStateOrAuthorizationUrl_COM473()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        h.ClairConfigOk();

        var result = await h.Service.StartLoginAsync();

        var all = string.Join("\n", h.Log.Lines);
        Assert.DoesNotContain(result.CodeVerifier, all);
        Assert.DoesNotContain(result.State, all);
        Assert.DoesNotContain(result.AuthUrl, all);
        Assert.DoesNotContain("code_challenge", all);
    }
}
