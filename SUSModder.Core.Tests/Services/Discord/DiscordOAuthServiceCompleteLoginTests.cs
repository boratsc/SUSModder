using System.Net;
using SUSModder.Core.Services.Discord;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services.Discord;

/// <summary>SUS-72 (SM-COM-490..492): zakończenie logowania Discord, wymiana kodu na tokeny. Atrapa HTTP, sztuczne tokeny.</summary>
public class DiscordOAuthServiceCompleteLoginTests
{
    private const string Redirect = "http://127.0.0.1:53124/susmodder/callback";

    private static async Task<(DiscordOAuthTestHarness H, OAuthStartResult Start)> StartedAsync()
    {
        var h = await DiscordOAuthTestHarness.CreateAsync();
        h.ClairConfigOk("client-123");
        h.TokenOk();
        h.UserOk();
        var start = await h.Service.StartLoginAsync();
        return (h, start);
    }

    private static string ReadRaw(DiscordOAuthTestHarness h, string column)
    {
        using var cmd = h.Db.GetConnection().CreateCommand();
        cmd.CommandText = $"SELECT {column} FROM discord_auth WHERE id = 1;";
        return (string)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task CompleteLogin_StateMismatch_FailsWithoutSendingCodeExchange_COM490()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, "obcy-state");

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(0, h.Count(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl));
        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task CompleteLogin_MissingStateInCallback_Fails_COM490()
    {
        var (h, _) = await StartedAsync();
        await using var __ = h;

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, null);

        Assert.False(result.Success);
        Assert.Equal(0, h.Count(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl));
    }

    [Fact]
    public async Task CompleteLogin_EmptyCode_FailsBeforeAnyHttp()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        var before = h.Handler.RequestCount;

        var result = await h.Service.CompleteLoginAsync("", Redirect, start.State);

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthCodeEmpty", result.ErrorMessage);
        Assert.Equal(before, h.Handler.RequestCount);
    }

    [Fact]
    public async Task CompleteLogin_WithoutStartLogin_FailsWithMissingVerifier()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync();

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, "s");

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthVerifierMissing", result.ErrorMessage);
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task CompleteLogin_Success_SavesEncryptedTokensOnly_COM491()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.True(result.Success);
        Assert.Null(result.ErrorMessage);
        var saved = await h.Repo.GetTokenInfoAsync();
        Assert.NotNull(saved);
        Assert.Equal(DiscordOAuthTestHarness.Enc("access-1"), saved!.AccessTokenEncrypted);
        Assert.Equal(DiscordOAuthTestHarness.Enc("refresh-1"), saved.RefreshTokenEncrypted);
        Assert.Equal("42", saved.DiscordUserId);
        Assert.Equal("tester", saved.DiscordUsername);
        Assert.Equal("Bearer", saved.TokenType);
        Assert.StartsWith("enc:", ReadRaw(h, "access_token_enc"));
        Assert.StartsWith("enc:", ReadRaw(h, "refresh_token_enc"));
    }

    [Fact]
    public async Task CompleteLogin_Success_SendsPkceFormAndBearerHeader_COM491()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;

        await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        var exchange = h.Handler.Requests.Single(r => r.Uri.ToString() == DiscordOAuthTestHarness.TokenUrl);
        Assert.Equal("authorization_code", DiscordOAuthTestHarness.FormValue(exchange, "grant_type"));
        Assert.Equal("code-1", DiscordOAuthTestHarness.FormValue(exchange, "code"));
        Assert.Equal(Redirect, DiscordOAuthTestHarness.FormValue(exchange, "redirect_uri"));
        Assert.Equal("client-123", DiscordOAuthTestHarness.FormValue(exchange, "client_id"));
        Assert.Equal(start.CodeVerifier, DiscordOAuthTestHarness.FormValue(exchange, "code_verifier"));
        var user = h.Handler.Requests.Single(r => r.Uri.ToString() == DiscordOAuthTestHarness.UserUrl);
        Assert.Equal("Bearer access-1", user.GetHeader("Authorization"));
    }

    [Fact]
    public async Task CompleteLogin_Success_ExpiryIsNowPlusExpiresIn_COM491()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.TokenOk(expiresIn: 7200);

        var before = DateTime.UtcNow;
        await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        var saved = (await h.Repo.GetTokenInfoAsync())!;
        Assert.InRange(saved.ExpiresAt.ToUniversalTime(), before.AddSeconds(7200 - 5), DateTime.UtcNow.AddSeconds(7200 + 5));
    }

    [Fact]
    public async Task CompleteLogin_Success_LogDoesNotLeakTokensOrVerifier_COM473()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;

        await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        var all = string.Join("\n", h.Log.Lines);
        Assert.DoesNotContain("access-1", all);
        Assert.DoesNotContain("refresh-1", all);
        Assert.DoesNotContain(start.CodeVerifier, all);
    }

    [Fact]
    public async Task CompleteLogin_SecondCompletionWithSameCode_IsRejected()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        Assert.True((await h.Service.CompleteLoginAsync("code-1", Redirect, start.State)).Success);

        var second = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(second.Success);
        Assert.Equal(1, h.Count(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl));
    }

    [Fact]
    public async Task CompleteLogin_ExchangeHttpError_FailsAndSavesNothing_COM492()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}");

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Null(await h.Repo.GetTokenInfoAsync());
        Assert.Equal(0, h.Count(HttpMethod.Get, DiscordOAuthTestHarness.UserUrl));
    }

    [Fact]
    public async Task CompleteLogin_InvalidJsonFromDiscord_FailsWithParseMessage_COM492()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.OK, "to nie jest json");

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthParseError", result.ErrorMessage);
        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Theory]
    [InlineData("{\"access_token\":\"\",\"expires_in\":1}")]
    [InlineData("null")]
    public async Task CompleteLogin_EmptyTokenResponse_Fails_COM492(string body)
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.OK, body);

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthTokenExchangeEmpty", result.ErrorMessage);
        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task CompleteLogin_UserInfoFailure_FailsAndSavesNoToken_COM492()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.Route(HttpMethod.Get, DiscordOAuthTestHarness.UserUrl, HttpStatusCode.Unauthorized, "{}");

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthUserInfoFailed", result.ErrorMessage);
        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task CompleteLogin_NetworkFailure_ReturnsNetworkErrorMessage()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.Routes["POST " + DiscordOAuthTestHarness.TokenUrl] = _ => throw new HttpRequestException("offline");

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthNetworkError", result.ErrorMessage);
        Assert.DoesNotContain("offline", result.ErrorMessage); // szczegóły wyjątku trafiają tylko do logu
    }

    [Fact]
    public async Task CompleteLogin_EncryptionFailure_ReturnsUnexpectedErrorAndSavesNothing()
    {
        await using var h = await DiscordOAuthTestHarness.CreateAsync(
            protect: _ => throw new PlatformNotSupportedException("brak DPAPI"));
        h.ClairConfigOk();
        h.TokenOk();
        h.UserOk();
        var start = await h.Service.StartLoginAsync();

        var result = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.False(result.Success);
        Assert.Equal("DiscordAuth.OAuthUnexpectedError", result.ErrorMessage);
        Assert.Null(await h.Repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task CompleteLogin_FailedAttempt_CanBeRetriedWithSameStart()
    {
        var (h, start) = await StartedAsync();
        await using var _ = h;
        h.Route(HttpMethod.Post, DiscordOAuthTestHarness.TokenUrl, HttpStatusCode.InternalServerError, "{}");
        Assert.False((await h.Service.CompleteLoginAsync("code-1", Redirect, start.State)).Success);
        h.TokenOk();

        var retry = await h.Service.CompleteLoginAsync("code-1", Redirect, start.State);

        Assert.True(retry.Success);
    }
}
