using System.Net;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Services.Discord;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services.Discord;

/// <summary>SUS-72 (SM-COM-520..522): klient usługi Clair dla serwerów Discord. Atrapa HTTP, bez sieci.</summary>
public class ClairDiscordServiceTests
{
    private static (ClairDiscordService Svc, FakeHttpMessageHandler Handler, RecordingDiagnosticsOutput Log) Create(
        Func<RecordedRequest, HttpResponseMessage> responder,
        string? baseUrl = "https://clair.test",
        string? endpoint = null)
    {
        var cfg = new Dictionary<string, string?>();
        if (baseUrl is not null) cfg["Configuration:ClairApiBaseUrl"] = baseUrl;
        if (endpoint is not null) cfg["Configuration:ClairApiSusmodderEndpoint"] = endpoint;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(cfg).Build();
        var handler = new FakeHttpMessageHandler(responder);
        var log = new RecordingDiagnosticsOutput();
        return (new ClairDiscordService(configuration, log, new HttpClient(handler)), handler, log);
    }

    private static HttpResponseMessage Ok(string json) => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json);

    [Fact]
    public async Task GetAccessibleGuilds_PostsTokenToGuildsPathAndReturnsList_COM520()
    {
        var (svc, handler, _) = Create(_ => Ok("""
            {"ok":true,"guilds":[
              {"guild_id":"1","guild_name":"Alfa","has_sustats":true,"sustats_server_name":"Alfa Stats","user_access_level":"owner"},
              {"guild_id":"2","guild_name":"Beta","has_sustats":false}]}
            """));

        var guilds = await svc.GetAccessibleGuildsAsync("discord-token-1");

        var req = handler.LastRequest;
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("https://clair.test/susmodder/guilds", req.Uri.ToString());
        Assert.Contains("\"discord_access_token\":\"discord-token-1\"", req.Body);
        Assert.Equal(2, guilds.Count);
        Assert.Equal("1", guilds[0].GuildId);
        Assert.True(guilds[0].HasSustats);
        Assert.Equal("Alfa Stats", guilds[0].SustatsServerName);
        Assert.Equal("owner", guilds[0].UserAccessLevel);
        Assert.False(guilds[1].HasSustats);
        Assert.Null(guilds[1].UserAccessLevel);
    }

    [Theory]
    [InlineData("{\"ok\":true,\"guilds\":[]}")]
    [InlineData("{\"ok\":true}")]
    [InlineData("null")]
    public async Task GetAccessibleGuilds_EmptyOrMissingList_ReturnsEmptyList_COM520(string body)
    {
        var (svc, _, _) = Create(_ => Ok(body));

        Assert.Empty(await svc.GetAccessibleGuildsAsync("t"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetAccessibleGuilds_HttpError_ThrowsHttpRequestException_COM520(HttpStatusCode code)
    {
        var (svc, _, _) = Create(_ => FakeHttpMessageHandler.Json(code, "{}"));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => svc.GetAccessibleGuildsAsync("t"));
        Assert.Contains(code.ToString(), ex.Message);
    }

    [Fact]
    public async Task Requests_SendDefaultHeaders_COM520()
    {
        var (svc, handler, _) = Create(_ => Ok("{\"ok\":true,\"guilds\":[]}"));

        await svc.GetAccessibleGuildsAsync("t");

        Assert.Equal("SUSModder/1.0", handler.LastRequest.GetHeader("User-Agent"));
        Assert.Equal("application/json", handler.LastRequest.GetHeader("Accept"));
    }

    [Fact]
    public async Task Requests_LogDoesNotContainDiscordAccessToken_COM473()
    {
        var (svc, _, log) = Create(_ => Ok("{\"ok\":true,\"guilds\":[]}"));

        await svc.GetAccessibleGuildsAsync("tajny-token-discord");

        Assert.DoesNotContain(log.Lines, l => l.Contains("tajny-token-discord"));
    }

    [Theory]
    [InlineData(401, "nieprawidłowy lub wygasł")]
    [InlineData(403, "Nie masz dostępu")]
    public async Task GetCredentials_AccessDenied_ThrowsUnauthorizedWithMessage_COM521(int code, string fragment)
    {
        var (svc, _, _) = Create(_ => FakeHttpMessageHandler.Json((HttpStatusCode)code, "{}"));

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.GetCredentialsAsync("t", "g1"));
        Assert.Contains(fragment, ex.Message);
    }

    [Fact]
    public async Task GetCredentials_OtherHttpError_ThrowsHttpRequestException_COM521()
    {
        var (svc, _, _) = Create(_ => FakeHttpMessageHandler.Json(HttpStatusCode.BadGateway, "{}"));

        await Assert.ThrowsAsync<HttpRequestException>(() => svc.GetCredentialsAsync("t", "g1"));
    }

    [Fact]
    public async Task GetCredentials_ReturnsServerNameTokenSecretAndEndpoint_COM522()
    {
        var (svc, handler, _) = Create(_ => Ok("""
            {"ok":true,"credentials":{"guild_id":"g1","server_name":"Alfa","token":"tok","secret":"sec","endpoint":"https://stats.test/api"}}
            """));

        var creds = await svc.GetCredentialsAsync("discord-token", "g1");

        Assert.Equal("https://clair.test/susmodder/credentials", handler.LastRequest.Uri.ToString());
        Assert.Contains("\"guild_id\":\"g1\"", handler.LastRequest.Body);
        Assert.Contains("\"discord_access_token\":\"discord-token\"", handler.LastRequest.Body);
        Assert.Equal("g1", creds.GuildId);
        Assert.Equal("Alfa", creds.ServerName);
        Assert.Equal("tok", creds.Token);
        Assert.Equal("sec", creds.Secret);
        Assert.Equal("https://stats.test/api", creds.Endpoint);
    }

    [Theory]
    [InlineData("null", "Empty credentials response")]
    [InlineData("{\"ok\":false}", "No credentials in response")]
    [InlineData("{\"ok\":true,\"credentials\":null}", "No credentials in response")]
    public async Task GetCredentials_MissingCredentials_ThrowsInvalidOperation_COM522(string body, string message)
    {
        var (svc, _, _) = Create(_ => Ok(body));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.GetCredentialsAsync("t", "g1"));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task GetOAuthConfig_ReturnsClientId_AndFetchesConfigPath()
    {
        var (svc, handler, _) = Create(_ => Ok("{\"ok\":true,\"discord_client_id\":\"cid\",\"auth_endpoint\":\"/a\"}"));

        var config = await svc.GetOAuthConfigAsync();

        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
        Assert.Equal("https://clair.test/susmodder/config", handler.LastRequest.Uri.ToString());
        Assert.True(config.Ok);
        Assert.Equal("cid", config.DiscordClientId);
        Assert.Equal("/a", config.AuthEndpoint);
    }

    [Fact]
    public async Task GetOAuthConfig_HttpErrorAndNullBody_Throw()
    {
        var (svc, _, _) = Create(_ => FakeHttpMessageHandler.Json(HttpStatusCode.NotFound, "{}"));
        await Assert.ThrowsAsync<HttpRequestException>(() => svc.GetOAuthConfigAsync());

        var (svc2, _, _) = Create(_ => Ok("null"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc2.GetOAuthConfigAsync());
    }

    [Theory]
    [InlineData("https://clair.test/", null, "https://clair.test/susmodder/config")]
    [InlineData("https://clair.test", "/api/v2", "https://clair.test/api/v2/config")]
    [InlineData(null, null, "https://clairbot.app/susmodder/config")]
    public async Task Urls_AreBuiltFromConfigurationWithDefaults(string? baseUrl, string? endpoint, string expected)
    {
        var (svc, handler, _) = Create(_ => Ok("{\"ok\":true}"), baseUrl, endpoint);

        await svc.GetOAuthConfigAsync();

        Assert.Equal(expected, handler.LastRequest.Uri.ToString());
    }
}
