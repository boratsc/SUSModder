using System.Net;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Discord;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services.Discord;

/// <summary>
/// SUS-72: wspólne środowisko testów logowania Discord. Prawdziwa baza SQLite w katalogu tymczasowym,
/// atrapa HTTP zamiast Clair i Discorda, szyfrowanie zastąpione odwracalnym znacznikiem (DPAPI jest tylko na Windows).
/// Wyłącznie sztuczne tokeny.
/// </summary>
internal sealed class DiscordOAuthTestHarness : IAsyncDisposable
{
    public const string ClairBase = "https://clair.test";
    public const string ConfigUrl = ClairBase + "/susmodder/config";
    public const string TokenUrl = "https://discord.com/api/oauth2/token";
    public const string RevokeUrl = "https://discord.com/api/oauth2/token/revoke";
    public const string UserUrl = "https://discord.com/api/users/@me";

    private readonly TempDirectory _temp = new("discord-oauth");

    public DatabaseService Db { get; private set; } = null!;
    public DiscordAuthRepository Repo { get; private set; } = null!;
    public RecordingDiagnosticsOutput Log { get; } = new();
    public FakeHttpMessageHandler Handler { get; private set; } = null!;
    public DiscordOAuthService Service { get; private set; } = null!;

    /// <summary>Odpowiedzi per adres (metoda + adres bez zapytania). Brak wpisu = 404.</summary>
    public Dictionary<string, Func<RecordedRequest, HttpResponseMessage>> Routes { get; } = new();

    public static string Enc(string plain) => "enc:" + plain;

    public static string Dec(string cipher) =>
        cipher.StartsWith("enc:", StringComparison.Ordinal)
            ? cipher[4..]
            : throw new CredentialProtectionException("nie da sie odszyfrowac", new InvalidOperationException());

    public static async Task<DiscordOAuthTestHarness> CreateAsync(
        string? clairBase = ClairBase,
        Func<string, string>? protect = null)
    {
        var h = new DiscordOAuthTestHarness();
        h.Db = await TestDatabase.CreateInitializedDatabaseAsync(h._temp.Path);
        h.Repo = new DiscordAuthRepository(h.Db);
        h.Handler = new FakeHttpMessageHandler(req =>
        {
            var key = req.Method + " " + req.Uri.GetLeftPart(UriPartial.Path);
            return h.Routes.TryGetValue(key, out var r)
                ? r(req)
                : FakeHttpMessageHandler.Json(HttpStatusCode.NotFound, "{}");
        });
        var cfg = new Dictionary<string, string?>();
        if (clairBase is not null) cfg["Configuration:ClairApiBaseUrl"] = clairBase;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(cfg).Build();
        h.Service = new DiscordOAuthService(configuration, h.Repo, h.Log, new HttpClient(h.Handler), protect ?? Enc, Dec);
        return h;
    }

    public void Route(HttpMethod method, string url, HttpStatusCode code, string json) =>
        Routes[method + " " + url] = _ => FakeHttpMessageHandler.Json(code, json);

    public void ClairConfigOk(string clientId = "client-123") =>
        Route(HttpMethod.Get, ConfigUrl, HttpStatusCode.OK, $"{{\"ok\":true,\"discord_client_id\":\"{clientId}\"}}");

    public void TokenOk(string access = "access-1", string refresh = "refresh-1", int expiresIn = 3600) =>
        Route(HttpMethod.Post, TokenUrl, HttpStatusCode.OK,
            $"{{\"access_token\":\"{access}\",\"token_type\":\"Bearer\",\"expires_in\":{expiresIn},\"refresh_token\":\"{refresh}\",\"scope\":\"identify guilds\"}}");

    public void UserOk(string id = "42", string name = "tester") =>
        Route(HttpMethod.Get, UserUrl, HttpStatusCode.OK, $"{{\"id\":\"{id}\",\"username\":\"{name}\"}}");

    public int Count(HttpMethod method, string url) =>
        Handler.Requests.Count(r => r.Method == method && r.Uri.GetLeftPart(UriPartial.Path) == url);

    public static string FormValue(RecordedRequest request, string key)
    {
        foreach (var pair in (request.Body ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv[0] == key) return Uri.UnescapeDataString(kv[1].Replace('+', ' '));
        }
        throw new InvalidOperationException("brak pola formularza " + key);
    }

    /// <summary>Zapisuje token bezpośrednio w bazie (stan "po restarcie", bez cache repozytorium).</summary>
    public async Task SeedTokenAsync(DateTime expiresAtUtc, string access = "access-1", string refresh = "refresh-1")
    {
        await Repo.SaveTokenInfoAsync(new DiscordTokenInfo
        {
            AccessTokenEncrypted = string.IsNullOrEmpty(access) ? "" : Enc(access),
            RefreshTokenEncrypted = string.IsNullOrEmpty(refresh) ? "" : Enc(refresh),
            ExpiresAt = expiresAtUtc,
            DiscordUserId = "42",
            DiscordUsername = "tester"
        });
        Restart();
    }

    /// <summary>Nowa instancja repozytorium i usługi na tej samej bazie: jak po ponownym uruchomieniu aplikacji.</summary>
    public void Restart()
    {
        Repo = new DiscordAuthRepository(Db);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ClairApiBaseUrl"] = ClairBase })
            .Build();
        Service = new DiscordOAuthService(configuration, Repo, Log, new HttpClient(Handler), Enc, Dec);
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        _temp.Dispose();
    }
}
