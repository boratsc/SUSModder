using System.Net;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services.Discord;

/// <summary>
/// SUS-72 (SM-COM-493..499): sesja Discord po restarcie, odświeżanie tokenów i wylogowanie.
/// Stan "po restarcie" to nowa instancja repozytorium (bez cache) na tej samej bazie. Wyłącznie sztuczne tokeny.
/// </summary>
public class DiscordOAuthServiceSessionTests
{
    [Fact]
    public async Task IsLoggedIn_NoStoredToken_ReturnsFalse_COM493()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();

        Assert.False(await h.Service.IsLoggedInAsync());
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task IsLoggedIn_ValidToken_ReturnsTrueWithoutRefresh_COM493()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddHours(2));

        Assert.True(await h.Service.IsLoggedInAsync());
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task IsLoggedIn_ExpiredTokenAndRefreshSucceeds_ReturnsTrue_COM493()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-10));
        h.ClairConfigOk();
        h.TokenOk("access-2", "refresh-2");

        Assert.True(await h.Service.IsLoggedInAsync());
        Assert.Equal(1, h.Count(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl));
    }

    [Fact]
    public async Task IsLoggedIn_ExpiredTokenAndRefreshFails_ReturnsFalse_COM493()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-10));
        h.ClairConfigOk();
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.InternalServerError, "{}");

        Assert.False(await h.Service.IsLoggedInAsync());
    }

    [Fact]
    public async Task IsLoggedIn_TokenExpiringInOneMinute_IsStillValid_COM493()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(1));

        Assert.True(await h.Service.IsLoggedInAsync());
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Refresh_Success_ReplacesTokensWithNewEncryptedOnes_COM494()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1), "old-access", "old-refresh");
        h.ClairConfigOk("client-9");
        h.TokenOk("new-access", "new-refresh", 1800);

        Assert.True(await h.Service.RefreshTokenAsync());

        var saved = (await h.Repo.GetTokenInfoAsync())!;
        Assert.Equal(DiscordOAuthTestHarness.Enc("new-access"), saved.AccessTokenEncrypted);
        Assert.Equal(DiscordOAuthTestHarness.Enc("new-refresh"), saved.RefreshTokenEncrypted);
        Assert.InRange(saved.ExpiresAt.ToUniversalTime(), DateTime.UtcNow.AddSeconds(1800 - 10), DateTime.UtcNow.AddSeconds(1800 + 10));
        var form = h.Handler.Requests.Single(r => r.Uri.ToString() == DiscordOAuthTestHarness.TokenUrl);
        Assert.Equal("refresh_token", DiscordOAuthTestHarness.FormValue(form, "grant_type"));
        Assert.Equal("old-refresh", DiscordOAuthTestHarness.FormValue(form, "refresh_token"));
        Assert.Equal("client-9", DiscordOAuthTestHarness.FormValue(form, "client_id"));
    }

    [Fact]
    public async Task Refresh_ResponseWithoutNewRefreshToken_KeepsOldOne_COM494()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1), "old-access", "old-refresh");
        h.ClairConfigOk();
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.OK,
            "{\"access_token\":\"new-access\",\"token_type\":\"Bearer\",\"expires_in\":600}");

        Assert.True(await h.Service.RefreshTokenAsync());

        var saved = (await h.Repo.GetTokenInfoAsync())!;
        Assert.Equal(DiscordOAuthTestHarness.Enc("new-access"), saved.AccessTokenEncrypted);
        Assert.Equal(DiscordOAuthTestHarness.Enc("old-refresh"), saved.RefreshTokenEncrypted);
    }

    [Fact]
    public async Task Refresh_NoStoredToken_Fails_COM495()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();

        Assert.False(await h.Service.RefreshTokenAsync());
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Refresh_NoRefreshToken_Fails_COM495()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1), refresh: "");

        Assert.False(await h.Service.RefreshTokenAsync());
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Refresh_RefreshTokenCannotBeDecrypted_FailsWithoutHttp_COM495()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1));
        using (var cmd = h.Db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "UPDATE discord_auth SET refresh_token_enc = 'uszkodzone' WHERE id = 1;";
            cmd.ExecuteNonQuery();
        }
        h.Restart();

        Assert.False(await h.Service.RefreshTokenAsync());
        Assert.Equal(0, h.Handler.RequestCount);
        Assert.NotNull(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task Refresh_ClientIdUnavailable_Fails_COM495()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1));
        h.Route(HttpMethod.Get, DiscordOAuthTestHarness.ConfigUrl, HttpStatusCode.InternalServerError, "{}");

        Assert.False(await h.Service.RefreshTokenAsync());
        Assert.Equal(0, h.Count(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl));
        Assert.NotNull(await h.Repo.GetTokenInfoAsync());
    }

    [Theory]
    [InlineData("{\"access_token\":\"\"}")]
    [InlineData("null")]
    public async Task Refresh_EmptyResponse_FailsAndKeepsStoredToken_COM495(string body)
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1), "old-access", "old-refresh");
        h.ClairConfigOk();
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.OK, body);

        Assert.False(await h.Service.RefreshTokenAsync());

        var saved = (await h.Repo.GetTokenInfoAsync())!;
        Assert.Equal(DiscordOAuthTestHarness.Enc("old-access"), saved.AccessTokenEncrypted);
    }

    [Fact]
    public async Task Refresh_Http400_ClearsLocalLoginData_COM496()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1));
        h.ClairConfigOk();
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}");

        Assert.False(await h.Service.RefreshTokenAsync());

        Assert.Null(await h.Repo.GetTokenInfoAsync());
        Assert.False(await h.Service.IsLoggedInAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Refresh_OtherHttpErrors_KeepLocalLoginData_COM497(HttpStatusCode code)
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1));
        h.ClairConfigOk();
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, code, "{}");

        Assert.False(await h.Service.RefreshTokenAsync());

        Assert.NotNull(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task Refresh_NetworkException_ReturnsFalseAndKeepsData_COM497()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1));
        h.ClairConfigOk();
        h.Routes["POST " + DiscordOAuthTestHarness.TokenUrl] = _ => throw new HttpRequestException("offline");

        Assert.False(await h.Service.RefreshTokenAsync());
        Assert.NotNull(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task Refresh_Log_DoesNotContainTokens_COM473()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddMinutes(-1), "old-access", "old-refresh");
        h.ClairConfigOk();
        h.TokenOk("new-access", "new-refresh");

        await h.Service.RefreshTokenAsync();

        var all = string.Join("\n", h.Log.Lines);
        foreach (var secret in new[] { "old-access", "old-refresh", "new-access", "new-refresh" })
            Assert.DoesNotContain(secret, all);
    }

    [Fact]
    public async Task Logout_RevokesTokenAtDiscordAndClearsLocalData_COM498()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddHours(1), "access-9", "refresh-9");
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.RevokeUrl, HttpStatusCode.OK, "{}");

        await h.Service.LogoutAsync();

        var revoke = h.Handler.Requests.Single(r => r.Uri.ToString() == DiscordOAuthTestHarness.RevokeUrl);
        Assert.Equal("access-9", DiscordOAuthTestHarness.FormValue(revoke, "token"));
        Assert.Equal("access_token", DiscordOAuthTestHarness.FormValue(revoke, "token_type_hint"));
        Assert.Null(await h.Repo.GetTokenInfoAsync());
        Assert.Null(await h.Service.GetUsernameAsync());
    }

    [Fact]
    public async Task Logout_RevokeRejectedByDiscord_StillClearsLocalData_COM499()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddHours(1));
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.RevokeUrl, HttpStatusCode.InternalServerError, "{}");

        await h.Service.LogoutAsync();

        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task Logout_RevokeThrows_StillClearsLocalData_COM499()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddHours(1));
        h.Routes["POST " + DiscordOAuthTestHarness.RevokeUrl] = _ => throw new HttpRequestException("offline");

        await h.Service.LogoutAsync();

        Assert.Null(await h.Repo.GetTokenInfoAsync());
        Assert.Contains(h.Log.Lines, l => l.Contains("revoke failed"));
    }

    [Fact]
    public async Task Logout_AccessTokenCannotBeDecrypted_SkipsRevokeButClearsLocalData_COM499()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddHours(1));
        using (var cmd = h.Db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "UPDATE discord_auth SET access_token_enc = 'uszkodzone' WHERE id = 1;";
            cmd.ExecuteNonQuery();
        }
        h.Restart();

        await h.Service.LogoutAsync();

        Assert.Equal(0, h.Count(HttpMethod.Post, DiscordOAuthTestHarness.RevokeUrl));
        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task Logout_WithoutStoredToken_DoesNothingAndDoesNotThrow()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();

        await h.Service.LogoutAsync();

        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Logout_AfterLogin_ForgetsPendingFlowSoCompleteLoginFails_COM498()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        h.ClairConfigOk();
        var start = await h.Service.StartLoginAsync();

        await h.Service.LogoutAsync();
        var result = await h.Service.CompleteLoginAsync("code", "http://127.0.0.1:53124/susmodder/callback", start.State);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task GetUsername_ReturnsStoredDiscordName()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();
        await h.SeedTokenAsync(DateTime.UtcNow.AddHours(1));

        Assert.Equal("tester", await h.Service.GetUsernameAsync());
    }

    [Fact]
    public async Task GetUsername_NoToken_ReturnsNull()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();

        Assert.Null(await h.Service.GetUsernameAsync());
    }
}
