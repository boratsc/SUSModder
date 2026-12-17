using System.Net;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Services.Discord;
using SUSModder.Services;
using SUSModder.Tests.Headless;
using SUSModder.ViewModels;
using SUSModder.Views;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-70 (COM-475..502): logowanie Discord w panelu SUStats na prawdziwym MainWindowViewModel i widoku
/// <see cref="SUStatsConfigView"/>: start logowania, oczekiwanie na przeglądarkę, sukces, anulowanie, timeout, błędy,
/// wylogowanie, wybór serwera, przywracanie sesji, brak podwójnego uruchomienia.
/// Prawdziwe zostają: MainWindowViewModel (otwieranie panelu), widok, SUStatsConfigViewModel, DiscordOAuthService,
/// ClairDiscordService, repozytoria SQLite i DPAPI (testy działają tylko na Windows). Podmienione: HTTP (Clair i Discord,
/// <see cref="DiscordRouteHandler"/>), listener loopback (<see cref="FakeLoopbackListener"/>, bez gniazda TCP) i otwieranie
/// przeglądarki (<see cref="Desktop.OpenUrlOverride"/>). Lokalizacja zwraca klucze (GetFormatted: "klucz|arg1,arg2").
/// "BUG?" oznacza zachowanie utrwalone testem, które wygląda na błąd; w tym PR go nie naprawiamy.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class DiscordLoginFlowTests : MainWindowHeadlessTestBase
{
    private const string Clair = "https://clair.test/susmodder";
    private const string Token = "https://discord.com/api/oauth2/token";
    private const string Revoke = "https://discord.com/api/oauth2/token/revoke";
    private const string User = "https://discord.com/api/users/@me";
    private const string Sustats = "guild-sustats";
    private const string Plain = "guild-plain";

    private readonly DiscordRouteHandler _http = new();
    private readonly FakeLoopbackListener _listener = new();
    private readonly List<string> _opened = new();
    private readonly List<Window> _windows = new();
    private bool _browserOpens = true;

    private DiscordAuthRepository _auth = null!;
    private SustatsCredentialsRepository _creds = null!;
    private UserSettingsRepository _settings = null!;
    private DiscordOAuthService _oauth = null!;
    private ClairDiscordService _clair = null!;

    public DiscordLoginFlowTests()
    {
        Desktop.OpenUrlOverride = url =>
        {
            _opened.Add(url);
            return _browserOpens;
        };
        SUStatsConfigViewModel.ClearGlobalSelection();
    }

    public override void Dispose()
    {
        Desktop.OpenUrlOverride = null;
        SUStatsConfigViewModel.GlobalSelectedServer = null;
        foreach (var w in _windows) w.Close();
        _listener.Dispose();
        base.Dispose();
    }

    // ---------- środowisko ----------

    private async Task<(SUStatsConfigViewModel Vm, SUStatsConfigView View)> OpenPanelAsync(
        Action? routes = null, bool loggedIn = false, bool activeGuild = false, DiscordTokenInfo? token = null)
    {
        await Db.InitializeAsync();
        _auth = new DiscordAuthRepository(Db);
        _creds = new SustatsCredentialsRepository(Db);
        _settings = new UserSettingsRepository(Db);
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Configuration:ClairApiBaseUrl"] = "https://clair.test" }).Build();
        var diag = new SilentDiagnostics();
        var client = new HttpClient(_http);
        _oauth = new DiscordOAuthService(config, _auth, diag, client, null, null);
        _clair = new ClairDiscordService(config, diag, client);

        _http.Json(HttpMethod.Get, Clair + "/config", HttpStatusCode.OK, "{\"ok\":true,\"discord_client_id\":\"client-123\"}");
        _http.Json(HttpMethod.Post, Token, HttpStatusCode.OK,
            "{\"access_token\":\"access-1\",\"token_type\":\"Bearer\",\"expires_in\":3600,\"refresh_token\":\"refresh-1\",\"scope\":\"identify guilds\"}");
        _http.Json(HttpMethod.Get, User, HttpStatusCode.OK, "{\"id\":\"42\",\"username\":\"tester\"}");
        _http.Json(HttpMethod.Post, Revoke, HttpStatusCode.OK, "{}");
        Guilds(Guild(Plain, "Alfa", false), Guild(Sustats, "Zeta", true));
        Credentials(HttpStatusCode.OK, CredentialsJson(Sustats, "Serwer Zeta", "tok-1", "sec-1"));

        routes?.Invoke();
        if (token != null) await _auth.SaveTokenInfoAsync(token);
        else if (loggedIn) await SeedTokenAsync();
        if (activeGuild) await SeedActiveGuildAsync();

        var vm = new SUStatsConfigViewModel(_oauth, _clair, _creds, _settings, _auth, diag,
            Services.GetRequiredService<ILocalizationService>(), _listener)
        {
            LoginTimeout = TimeSpan.FromSeconds(30)
        };
        // Widok sam próbuje zbudować VM z DI (bez serwisów Discord spada na konstruktor projektanta); podmieniamy go na nasz.
        var view = new SUStatsConfigView { DataContext = vm };
        var window = HeadlessViewHelpers.Host(view);
        _windows.Add(window);
        Pump();
        return (vm, view);
    }

    private async Task SeedTokenAsync(DateTime? expiresAt = null) =>
        await _auth.SaveTokenInfoAsync(new DiscordTokenInfo
        {
            AccessTokenEncrypted = CredentialProtector.Protect("seed-access"),
            RefreshTokenEncrypted = CredentialProtector.Protect("seed-refresh"),
            TokenType = "Bearer",
            ExpiresAt = expiresAt ?? DateTime.UtcNow.AddHours(1),
            DiscordUserId = "42",
            DiscordUsername = "seeded",
        });

    private void Guilds(params string[] guildJson) =>
        _http.Json(HttpMethod.Post, Clair + "/guilds", HttpStatusCode.OK,
            "{\"ok\":true,\"guilds\":[" + string.Join(",", guildJson) + "]}");

    private static string Guild(string id, string name, bool sustats) =>
        $"{{\"guild_id\":\"{id}\",\"guild_name\":\"{name}\",\"has_sustats\":{(sustats ? "true" : "false")}}}";

    private static string CredentialsJson(string guildId, string server, string token, string secret) =>
        $"{{\"ok\":true,\"credentials\":{{\"guild_id\":\"{guildId}\",\"server_name\":\"{server}\",\"token\":\"{token}\",\"secret\":\"{secret}\",\"endpoint\":\"https://stats.test\"}}}}";

    private void Credentials(HttpStatusCode code, string json) =>
        _http.Json(HttpMethod.Post, Clair + "/credentials", code, json);

    private static void Pump() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    private static Button LoginButton(SUStatsConfigView view, SUStatsConfigViewModel vm) =>
        HeadlessViewHelpers.ButtonFor(view, vm.LoginCommand);

    private static string? StateFrom(string url) =>
        System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["state"];

    private async Task StartLoginAsync(SUStatsConfigViewModel vm, SUStatsConfigView view)
    {
        var before = _opened.Count;
        HeadlessViewHelpers.Press(LoginButton(view, vm));
        await WaitUntilAsync(() => _opened.Count > before || !vm.IsLoginInProgress, "otwarcie przeglądarki");
    }

    private void Callback(string? state = null, string code = "code-1") =>
        _listener.RaiseCodeReceived(code, state ?? StateFrom(_opened[^1]));

    private static Task WaitForIdleAsync(SUStatsConfigViewModel vm) =>
        WaitUntilAsync(() => !vm.IsLoginInProgress && !vm.IsLoadingGuilds, "koniec logowania");

    private async Task<(SUStatsConfigViewModel Vm, SUStatsConfigView View)> LoginSuccessfullyAsync()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);
        Callback();
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "zalogowanie");
        return (vm, view);
    }

    private static bool Visible(Control view, string cssText) =>
        HeadlessViewHelpers.All<Button>(view).Any(b => b.Content as string == cssText && b.IsEffectivelyVisible);

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int attempts = 1500)
    {
        for (var i = 0; i < attempts && !condition(); i++)
        {
            Pump();
            await Task.Delay(10);
        }
        Pump();
        Assert.True(condition(), $"Warunek nie został spełniony w limicie czasu: {what}.");
    }

    // ---------- panel w oknie głównym ----------

    [AvaloniaFact]
    public async Task ShowSUStatsConfigCommand_OpensPanelAndClosesOthers()
    {
        var main = await CreateViewModelAsync();
        main.IsAppSettingsVisible = true;
        main.IsAdditionalActionsVisible = false;

        await main.ShowSUStatsConfigCommand.Execute().ToTask();

        Assert.True(main.IsSUStatsConfigVisible);
        Assert.False(main.IsAppSettingsVisible);
        Assert.False(main.IsInfoPanelVisible);
        Assert.Null(main.SelectedMod);
        Assert.Equal("UI.Menu.SUStats", main.ToolModalTitle);
        Assert.True(main.IsAnyToolModalOpen);
    }

    [AvaloniaFact]
    public async Task OpeningAnotherPanel_HidesSUStatsPanel_WithoutTouchingLoginState()
    {
        var main = await CreateViewModelAsync();
        var (vm, view) = await LoginSuccessfullyAsync();
        await main.ShowSUStatsConfigCommand.Execute().ToTask();

        await main.ShowAdditionalActionsCommand.Execute().ToTask();

        Assert.False(main.IsSUStatsConfigVisible);
        // Panel to osobny VM: zamknięcie panelu w oknie głównym nie wylogowuje.
        Assert.True(vm.IsLoggedIn);
        Assert.NotNull(await _auth.GetTokenInfoAsync());
    }

    // ---------- stan początkowy ----------

    [AvaloniaFact]
    public async Task InitialState_NotLoggedIn_ShowsLoginButtonOnly()
    {
        var (vm, view) = await OpenPanelAsync();

        Assert.False(vm.IsLoggedIn);
        Assert.False(vm.IsLoginInProgress);
        Assert.True(vm.ShowLoginPanel);
        Assert.False(vm.ShowLoggedInPanel);
        Assert.False(vm.HasError);
        Assert.Contains("DiscordAuth.LoginPrompt", HeadlessViewHelpers.Texts(view));
        Assert.True(LoginButton(view, vm).IsEnabled);
        Assert.Empty(_opened);
        Assert.Empty(_http.Requests);
    }

    // ---------- start logowania i oczekiwanie na przeglądarkę ----------

    [AvaloniaFact]
    public async Task Login_Start_OpensBrowserWithPkceUrl_AndWaitsForCallback()
    {
        var (vm, view) = await OpenPanelAsync();

        await StartLoginAsync(vm, view);

        var url = Assert.Single(_opened);
        Assert.StartsWith("https://discord.com/", url);
        Assert.Contains("client_id=client-123", url);
        Assert.Contains("code_challenge=", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.False(string.IsNullOrEmpty(StateFrom(url)));
        Assert.Contains(Uri.EscapeDataString("http://127.0.0.1:53124/susmodder/callback"), url);
        Assert.Equal(new[] { 53124 }, _listener.StartedPorts);
        // Oczekiwanie: pasek "w toku", panel logowania ukryty, brak błędu, żadnej wymiany tokenu.
        Assert.True(vm.IsLoginInProgress);
        Assert.False(vm.ShowLoginPanel);
        Assert.False(vm.IsLoggedIn);
        Assert.False(vm.HasError);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));
        Assert.False(LoginButton(view, vm).IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Login_WhileInProgress_CommandIsDisabled_AndButtonHidden()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);

        // Zwykłą drogą (przycisk) drugiego logowania nie da się uruchomić: komenda jest zablokowana, a przycisk ukryty.
        Assert.False(((ICommand)vm.LoginCommand).CanExecute(null));
        Assert.False(LoginButton(view, vm).IsEffectivelyVisible);
        Assert.Single(_opened);
        Assert.Equal(1, _http.Count(HttpMethod.Get, Clair + "/config"));
        Assert.Single(_listener.StartedPorts);
    }

    [AvaloniaFact]
    public async Task Login_ExecutedDirectlyWhileInProgress_StartsSecondFlow()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);

        ((ICommand)vm.LoginCommand).Execute(null);
        await WaitUntilAsync(() => _opened.Count == 2, "druga przeglądarka");

        // BUG? ICommand.Execute pomija CanExecute, więc wywołanie wprost (nie z przycisku) uruchamia drugi przepływ:
        // druga karta przeglądarki, nowy state i restart listenera, a pierwszy callback staje się nieważny.
        Assert.Equal(2, _http.Count(HttpMethod.Get, Clair + "/config"));
        Assert.Equal(2, _listener.StartedPorts.Count);
        Assert.NotEqual(StateFrom(_opened[0]), StateFrom(_opened[1]));
    }

    // ---------- sukces ----------

    [AvaloniaFact]
    public async Task Login_Success_ExchangesCode_SavesEncryptedToken_AndSwitchesPanels()
    {
        var (vm, view) = await LoginSuccessfullyAsync();

        Assert.True(vm.IsLoggedIn);
        Assert.False(vm.IsLoginInProgress);
        Assert.Equal("tester", vm.DiscordUsername);
        Assert.Equal("DiscordAuth.LoggedInAs|tester", vm.StatusText);
        Assert.False(vm.ShowLoginPanel);
        Assert.True(vm.ShowLoggedInPanel);
        Assert.False(vm.HasError);

        var exchange = _http.Requests.Single(r => r.Method == HttpMethod.Post && r.Url == Token);
        Assert.Contains("grant_type=authorization_code", exchange.Body);
        Assert.Contains("code=code-1", exchange.Body);
        Assert.Contains("code_verifier=", exchange.Body);

        var stored = await _auth.GetTokenInfoAsync();
        Assert.NotNull(stored);
        Assert.Equal("tester", stored!.DiscordUsername);
        Assert.NotEqual("access-1", stored.AccessTokenEncrypted);
        Assert.Equal("access-1", CredentialProtector.Unprotect(stored.AccessTokenEncrypted));

        Assert.True(Visible(view, "DiscordAuth.LogoutButton"));
        Assert.False(LoginButton(view, vm).IsEffectivelyVisible);
        Assert.Contains("DiscordAuth.SelectGuild", HeadlessViewHelpers.Texts(view));
    }

    [AvaloniaFact]
    public async Task Login_Success_LoadsGuilds_SustatsFirstThenByName_WithoutAutoSelecting()
    {
        var (vm, view) = await LoginSuccessfullyAsync();

        Assert.Equal(new[] { Sustats, Plain }, vm.AvailableGuilds.Select(g => g.GuildId));
        Assert.True(vm.ShowGuildSelector);
        Assert.False(vm.ShowNoGuildsMessage);
        Assert.Null(vm.SelectedGuild);
        Assert.Null(SUStatsConfigViewModel.GlobalSelectedServer);
        Assert.Equal(1, _http.Count(HttpMethod.Post, Clair + "/guilds"));
        Assert.Equal(0, _http.Count(HttpMethod.Post, Clair + "/credentials"));
    }

    [AvaloniaFact]
    public async Task Login_Success_WithNoGuilds_ShowsNoGuildsMessage()
    {
        var (vm, view) = await OpenPanelAsync(() => Guilds());
        await StartLoginAsync(vm, view);
        Callback();
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "zalogowanie");

        Assert.Empty(vm.AvailableGuilds);
        Assert.False(vm.ShowGuildSelector);
        Assert.True(vm.ShowNoGuildsMessage);
        Assert.Contains("DiscordAuth.NoGuilds", HeadlessViewHelpers.Texts(view));
    }

    [AvaloniaFact]
    public async Task Login_Success_ClearsPreviousError()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);
        _listener.RaiseErrorOccurred("access_denied");
        await WaitForIdleAsync(vm);
        Assert.True(vm.HasError);

        await StartLoginAsync(vm, view);
        Assert.False(vm.HasError);
        Callback();
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "zalogowanie");

        Assert.False(vm.HasError);
        Assert.Equal(2, _opened.Count);
    }

    // ---------- anulowanie i błędy przeglądarki ----------

    [AvaloniaFact]
    public async Task Login_CancelledInBrowser_ShowsError_AndAllowsRetry()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);

        _listener.RaiseErrorOccurred("access_denied");
        await WaitForIdleAsync(vm);

        // BUG? Surowy kod z Discorda ("access_denied") trafia do użytkownika jako argument komunikatu, bez tłumaczenia.
        Assert.Equal("DiscordAuth.LoginError|access_denied", vm.ErrorMessage);
        Assert.True(vm.HasError);
        Assert.False(vm.IsLoggedIn);
        Assert.True(vm.ShowLoginPanel);
        Assert.True(LoginButton(view, vm).IsEffectivelyVisible);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));
        Assert.Null(await _auth.GetTokenInfoAsync());
        Assert.Contains("access_denied", HeadlessViewHelpers.Texts(view).Single(t => t != null && t.StartsWith("DiscordAuth.LoginError")));
    }

    [AvaloniaFact]
    public async Task Login_CallbackWithoutCode_ShowsLocalizedMissingCode()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);

        _listener.RaiseErrorOccurred(OAuthLoopbackListener.MissingCodeError);
        await WaitForIdleAsync(vm);

        Assert.Equal("DiscordAuth.LoginError|DiscordAuth.CallbackMissingCode", vm.ErrorMessage);
        Assert.False(vm.IsLoggedIn);
    }

    [AvaloniaFact]
    public async Task Login_ListenerFailsToStart_ShowsPortError_AndDoesNotOpenBrowser()
    {
        var (vm, view) = await OpenPanelAsync();
        _listener.FailStartWith = OAuthLoopbackListener.StartFailedError;

        HeadlessViewHelpers.Press(LoginButton(view, vm));
        await WaitForIdleAsync(vm);

        Assert.Equal("DiscordAuth.ListenerStartFailed|53124", vm.ErrorMessage);
        Assert.Empty(_opened);
        Assert.False(vm.IsLoginInProgress);
        Assert.True(vm.ShowLoginPanel);
    }

    [AvaloniaFact]
    public async Task Login_BrowserCannotBeOpened_ShowsError_AndStopsWaiting()
    {
        _browserOpens = false;
        var (vm, view) = await OpenPanelAsync();

        HeadlessViewHelpers.Press(LoginButton(view, vm));
        await WaitForIdleAsync(vm);

        Assert.Equal("DiscordAuth.LoginError|DiscordAuth.BrowserOpenFailed", vm.ErrorMessage);
        Assert.Single(_opened);
        Assert.False(vm.IsLoginInProgress);
        Assert.True(vm.ShowLoginPanel);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));
    }

    // ---------- timeout ----------

    [AvaloniaFact]
    public async Task Login_NoCallbackBeforeTimeout_ShowsSessionExpired_AndAllowsRetry()
    {
        var (vm, view) = await OpenPanelAsync();
        vm.LoginTimeout = TimeSpan.FromMilliseconds(100);

        HeadlessViewHelpers.Press(LoginButton(view, vm));
        await WaitUntilAsync(() => vm.HasError, "timeout logowania");
        await WaitForIdleAsync(vm);

        // BUG? Po timeoucie użytkownik widzi "Sesja Discord wygasła", choć nigdy nie był zalogowany (powinien dostać komunikat o braku odpowiedzi z przeglądarki).
        Assert.Equal("DiscordAuth.SessionExpired", vm.ErrorMessage);
        Assert.False(vm.IsLoggedIn);
        Assert.True(vm.ShowLoginPanel);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));

        // Spóźniony kod z przeglądarki po timeoucie nic nie robi.
        Callback();
        await Task.Delay(50);
        Pump();
        Assert.False(vm.IsLoggedIn);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));

        // Ponowna próba działa i kończy się sukcesem.
        vm.LoginTimeout = TimeSpan.FromSeconds(30);
        await StartLoginAsync(vm, view);
        Callback();
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "zalogowanie po timeoucie");
        Assert.False(vm.HasError);
    }

    // ---------- błędy po stronie usług ----------

    [AvaloniaFact]
    public async Task Login_ClairConfigFails_ShowsError_WithoutBrowserOrListener()
    {
        var (vm, view) = await OpenPanelAsync();
        _http.Json(HttpMethod.Get, Clair + "/config", HttpStatusCode.InternalServerError, "{}");

        HeadlessViewHelpers.Press(LoginButton(view, vm));
        await WaitForIdleAsync(vm);

        // BUG? Do użytkownika trafia surowy komunikat wyjątku HttpClient (po angielsku, z kodem 500), a nie tekst z lokalizacji.
        Assert.StartsWith("DiscordAuth.LoginError|", vm.ErrorMessage);
        Assert.Contains("500", vm.ErrorMessage);
        Assert.Empty(_opened);
        Assert.Empty(_listener.StartedPorts);
        Assert.False(vm.IsLoginInProgress);
        Assert.True(vm.ShowLoginPanel);
    }

    [AvaloniaFact]
    public async Task Login_CallbackWithWrongState_IsRejected_WithoutTokenExchange()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);

        Callback(state: "podrobiony-state");
        await WaitForIdleAsync(vm);

        Assert.StartsWith("DiscordAuth.LoginError|", vm.ErrorMessage);
        Assert.False(vm.IsLoggedIn);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));
        Assert.Null(await _auth.GetTokenInfoAsync());
    }

    [AvaloniaFact]
    public async Task Login_CallbackWithoutState_IsRejected()
    {
        var (vm, view) = await OpenPanelAsync();
        await StartLoginAsync(vm, view);

        _listener.RaiseCodeReceived("code-1", null);
        await WaitForIdleAsync(vm);

        Assert.StartsWith("DiscordAuth.LoginError|", vm.ErrorMessage);
        Assert.False(vm.IsLoggedIn);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));
    }

    [AvaloniaFact]
    public async Task Login_TokenExchangeRejected_ShowsError_AndSavesNothing()
    {
        var (vm, view) = await OpenPanelAsync();
        _http.Json(HttpMethod.Post, Token, HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}");
        await StartLoginAsync(vm, view);

        Callback();
        await WaitForIdleAsync(vm);

        Assert.StartsWith("DiscordAuth.LoginError|", vm.ErrorMessage);
        Assert.False(vm.IsLoggedIn);
        Assert.True(vm.ShowLoginPanel);
        Assert.Null(await _auth.GetTokenInfoAsync());
        Assert.Equal(0, _http.Count(HttpMethod.Post, Clair + "/guilds"));
    }

    [AvaloniaFact]
    public async Task Login_UserInfoRejected_ShowsError_AndSavesNothing()
    {
        var (vm, view) = await OpenPanelAsync();
        _http.Json(HttpMethod.Get, User, HttpStatusCode.Unauthorized, "{}");
        await StartLoginAsync(vm, view);

        Callback();
        await WaitForIdleAsync(vm);

        Assert.StartsWith("DiscordAuth.LoginError|", vm.ErrorMessage);
        Assert.False(vm.IsLoggedIn);
        Assert.Null(await _auth.GetTokenInfoAsync());
    }

    [AvaloniaFact]
    public async Task Login_GuildListFails_StaysLoggedIn_ButShowsRawError()
    {
        var (vm, view) = await OpenPanelAsync();
        _http.Json(HttpMethod.Post, Clair + "/guilds", HttpStatusCode.InternalServerError, "{}");
        await StartLoginAsync(vm, view);

        Callback();
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "zalogowanie");

        Assert.True(vm.ShowLoggedInPanel);
        Assert.Empty(vm.AvailableGuilds);
        // BUG? Błąd pobrania serwerów pokazuje surowy wyjątek ("Clair API guilds returned ...") zamiast zlokalizowanego tekstu,
        // a obok widać komunikat "brak serwerów", który wprowadza w błąd (to błąd sieci, nie brak serwerów).
        Assert.Contains("guilds returned", vm.ErrorMessage);
        Assert.True(vm.HasError);
        Assert.True(vm.ShowNoGuildsMessage);
    }

    // ---------- wylogowanie ----------

    [AvaloniaFact]
    public async Task Logout_RevokesToken_ClearsLocalState_AndReturnsToLoginPanel()
    {
        var (vm, view) = await LoginSuccessfullyAsync();
        vm.SelectedGuild = vm.AvailableGuilds.Single(g => g.GuildId == Sustats);
        await WaitUntilAsync(() => SUStatsConfigViewModel.GlobalSelectedServer != null, "wybór serwera");

        HeadlessViewHelpers.Press(HeadlessViewHelpers.ButtonFor(view, vm.LogoutCommand));
        await WaitUntilAsync(() => !vm.IsLoggedIn, "wylogowanie");

        Assert.Equal(1, _http.Count(HttpMethod.Post, Revoke));
        Assert.Contains("token=access-1", _http.Requests.Single(r => r.Url == Revoke).Body);
        Assert.Null(await _auth.GetTokenInfoAsync());
        Assert.Null(await _creds.GetActiveAsync());
        Assert.True(string.IsNullOrEmpty(_settings.LoadSettings().ActiveSustatsGuildId));
        Assert.Null(SUStatsConfigViewModel.GlobalSelectedServer);
        Assert.False(SUStatsConfigViewModel.HasSelectedServer);
        Assert.Null(vm.DiscordUsername);
        Assert.Empty(vm.AvailableGuilds);
        Assert.True(vm.ShowLoginPanel);
        Assert.False(vm.ShowLoggedInPanel);
        Assert.False(vm.ShowGuildSelector);
        Assert.False(vm.ShowNoGuildsMessage);
        Assert.True(LoginButton(view, vm).IsEffectivelyVisible);
        Assert.False(Visible(view, "DiscordAuth.LogoutButton"));
    }

    [AvaloniaFact]
    public async Task Logout_WhenRevokeFails_StillLogsOutLocally()
    {
        var (vm, view) = await LoginSuccessfullyAsync();
        _http.Json(HttpMethod.Post, Revoke, HttpStatusCode.InternalServerError, "{}");

        HeadlessViewHelpers.Press(HeadlessViewHelpers.ButtonFor(view, vm.LogoutCommand));
        await WaitUntilAsync(() => !vm.IsLoggedIn, "wylogowanie");

        Assert.Equal(1, _http.Count(HttpMethod.Post, Revoke));
        Assert.Null(await _auth.GetTokenInfoAsync());
        Assert.True(vm.ShowLoginPanel);
    }

    [AvaloniaFact]
    public async Task Logout_ThenLoginAgain_StartsFreshFlow()
    {
        var (vm, view) = await LoginSuccessfullyAsync();
        HeadlessViewHelpers.Press(HeadlessViewHelpers.ButtonFor(view, vm.LogoutCommand));
        await WaitUntilAsync(() => !vm.IsLoggedIn, "wylogowanie");

        await StartLoginAsync(vm, view);
        Callback();
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "ponowne zalogowanie");

        Assert.Equal(2, _opened.Count);
        Assert.NotEqual(StateFrom(_opened[0]), StateFrom(_opened[1]));
        Assert.Equal(2, _http.Count(HttpMethod.Get, Clair + "/config"));
        Assert.Equal("tester", vm.DiscordUsername);
        Assert.NotNull(await _auth.GetTokenInfoAsync());
    }

    [AvaloniaFact]
    public async Task Logout_DoesNotClearEarlierError()
    {
        var (vm, view) = await OpenPanelAsync(loggedIn: true);
        _http.Json(HttpMethod.Post, Clair + "/guilds", HttpStatusCode.InternalServerError, "{}");
        vm.RefreshGuildsCommand.Execute().Subscribe();
        await WaitUntilAsync(() => vm.HasError && !vm.IsLoadingGuilds, "błąd serwerów");

        HeadlessViewHelpers.Press(HeadlessViewHelpers.ButtonFor(view, vm.LogoutCommand));
        await WaitUntilAsync(() => !vm.IsLoggedIn, "wylogowanie");

        // BUG? Wylogowanie nie czyści ErrorMessage: czerwony błąd o serwerach zostaje pod przyciskiem logowania.
        Assert.True(vm.HasError);
        Assert.True(vm.ShowLoginPanel);
    }

    // ---------- przywracanie sesji ----------

    [AvaloniaFact]
    public async Task Startup_WithValidToken_RestoresLoggedInState_WithoutBrowser()
    {
        var (vm, view) = await OpenPanelAsync(loggedIn: true);
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "przywrócenie sesji");

        Assert.Equal("seeded", vm.DiscordUsername);
        Assert.Equal(2, vm.AvailableGuilds.Count);
        Assert.True(vm.ShowLoggedInPanel);
        Assert.False(LoginButton(view, vm).IsEffectivelyVisible);
        Assert.Empty(_opened);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Token));
        // Do Clair idzie odszyfrowany token zapisany w bazie.
        Assert.Contains("seed-access", _http.Requests.Single(r => r.Url == Clair + "/guilds").Body);
    }

    [AvaloniaFact]
    public async Task Startup_WithoutToken_ShowsLoginPanel()
    {
        var (vm, _) = await OpenPanelAsync();
        await Task.Delay(50);
        Pump();

        Assert.False(vm.IsLoggedIn);
        Assert.True(vm.ShowLoginPanel);
        Assert.Empty(_http.Requests);
    }

    private static DiscordTokenInfo ExpiredToken() => new()
    {
        AccessTokenEncrypted = CredentialProtector.Protect("old-access"),
        RefreshTokenEncrypted = CredentialProtector.Protect("old-refresh"),
        ExpiresAt = DateTime.UtcNow.AddHours(-1),
        DiscordUserId = "42",
        DiscordUsername = "seeded",
    };

    [AvaloniaFact]
    public async Task Startup_WithExpiredToken_RefreshesIt_AndRestoresSession()
    {
        var (vm, _) = await OpenPanelAsync(token: ExpiredToken());
        await WaitUntilAsync(() => vm.IsLoggedIn && !vm.IsLoadingGuilds, "odświeżenie i przywrócenie");

        var refresh = _http.Requests.Single(r => r.Url == Token).Body;
        Assert.Contains("grant_type=refresh_token", refresh);
        Assert.Contains("refresh_token=old-refresh", refresh);
        Assert.Equal("seeded", vm.DiscordUsername);
    }

    [AvaloniaFact]
    public async Task Startup_WithExpiredToken_AndRefreshRejected_StaysLoggedOut()
    {
        var (vm, view) = await OpenPanelAsync(
            () => _http.Json(HttpMethod.Post, Token, HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}"),
            token: ExpiredToken());
        await WaitUntilAsync(() => _http.Count(HttpMethod.Post, Token) > 0, "próba odświeżenia");
        await Task.Delay(100);
        Pump();

        Assert.False(vm.IsLoggedIn);
        Assert.True(vm.ShowLoginPanel);
        Assert.False(vm.HasError);
        Assert.True(LoginButton(view, vm).IsEffectivelyVisible);
        Assert.Equal(0, _http.Count(HttpMethod.Post, Clair + "/guilds"));
    }

    // ---------- wybór serwera ----------

    [AvaloniaFact]
    public async Task SelectGuild_WithSustats_SavesEncryptedCredentials_AndPublishesSelection()
    {
        var (vm, _) = await LoginSuccessfullyAsync();

        vm.SelectedGuild = vm.AvailableGuilds.Single(g => g.GuildId == Sustats);
        await WaitUntilAsync(() => SUStatsConfigViewModel.GlobalSelectedServer != null, "wybór serwera");

        var selected = SUStatsConfigViewModel.GlobalSelectedServer!;
        Assert.Equal("Serwer Zeta", selected.ServerName);
        Assert.Equal("tok-1", selected.Token);
        Assert.Equal("sec-1", selected.Secret);
        Assert.Equal("https://stats.test", selected.Endpoint);
        Assert.True(SUStatsConfigViewModel.HasSelectedServer);
        Assert.Equal(Sustats, _settings.LoadSettings().ActiveSustatsGuildId);
        var stored = await _creds.GetActiveAsync();
        Assert.NotNull(stored);
        Assert.NotEqual("tok-1", stored!.TokenEncrypted);
        Assert.Equal("tok-1", CredentialProtector.Unprotect(stored.TokenEncrypted));
        Assert.Contains("access-1", _http.Requests.Single(r => r.Url == Clair + "/credentials").Body);
        Assert.False(vm.HasError);
    }

    [AvaloniaFact]
    public async Task SelectGuild_WithoutSustats_DoesNotRequestCredentials()
    {
        var (vm, _) = await LoginSuccessfullyAsync();

        vm.SelectedGuild = vm.AvailableGuilds.Single(g => g.GuildId == Plain);
        await Task.Delay(100);
        Pump();

        Assert.Equal(0, _http.Count(HttpMethod.Post, Clair + "/credentials"));
        Assert.Null(SUStatsConfigViewModel.GlobalSelectedServer);
        Assert.Null(await _creds.GetActiveAsync());
        Assert.False(vm.HasError);
    }

    [AvaloniaFact]
    public async Task SelectGuild_AccessDenied_ShowsCredentialsError_AndKeepsNoSelection()
    {
        var (vm, _) = await LoginSuccessfullyAsync();
        Credentials(HttpStatusCode.Forbidden, "{}");

        vm.SelectedGuild = vm.AvailableGuilds.Single(g => g.GuildId == Sustats);
        await WaitUntilAsync(() => vm.HasError, "błąd poświadczeń");

        Assert.StartsWith("DiscordAuth.CredentialsError|", vm.ErrorMessage);
        Assert.Null(SUStatsConfigViewModel.GlobalSelectedServer);
        Assert.Null(await _creds.GetActiveAsync());
        Assert.True(vm.IsLoggedIn);
    }

    [AvaloniaFact]
    public async Task SelectGuild_AfterTokenRemoved_ShowsSessionExpired()
    {
        var (vm, _) = await LoginSuccessfullyAsync();
        await _auth.ClearTokenAsync();

        vm.SelectedGuild = vm.AvailableGuilds.Single(g => g.GuildId == Sustats);
        await WaitUntilAsync(() => vm.HasError, "błąd sesji");

        Assert.Equal("DiscordAuth.SessionExpired", vm.ErrorMessage);
        // BUG? Panel nadal pokazuje stan "zalogowany", choć token zniknął z bazy; jedyną wskazówką jest czerwony komunikat.
        Assert.True(vm.IsLoggedIn);
    }

    [AvaloniaFact]
    public async Task RefreshGuilds_Button_ReloadsList()
    {
        var (vm, view) = await LoginSuccessfullyAsync();
        Guilds(Guild("guild-new", "Nowy", true));

        HeadlessViewHelpers.Press(HeadlessViewHelpers.ButtonFor(view, vm.RefreshGuildsCommand));
        await WaitUntilAsync(() => vm.AvailableGuilds.Count == 1 && !vm.IsLoadingGuilds, "odświeżenie listy");

        Assert.Equal("guild-new", vm.AvailableGuilds.Single().GuildId);
        Assert.Equal(2, _http.Count(HttpMethod.Post, Clair + "/guilds"));
    }

    // ---------- aktywny serwer po restarcie ----------

    private async Task SeedActiveGuildAsync()
    {
        await _creds.SaveAsync(new SustatsCredentials
        {
            GuildId = Sustats,
            ServerName = "Stara nazwa",
            TokenEncrypted = CredentialProtector.Protect("old-tok"),
            SecretEncrypted = CredentialProtector.Protect("old-sec"),
            Endpoint = "https://old.test",
        });
        _settings.UpdateSetting("active_sustats_guild_id", Sustats);
    }

    [AvaloniaFact]
    public async Task Startup_WithActiveGuild_RefreshesCredentials_AndSelectsGuild()
    {
        var (vm, _) = await OpenPanelAsync(loggedIn: true, activeGuild: true);
        await WaitUntilAsync(() => SUStatsConfigViewModel.GlobalSelectedServer?.Token == "tok-1", "odświeżenie poświadczeń");

        Assert.Equal(Sustats, vm.SelectedGuild?.GuildId);
        Assert.Equal("Serwer Zeta", SUStatsConfigViewModel.GlobalSelectedServer!.ServerName);
        Assert.Equal("tok-1", CredentialProtector.Unprotect((await _creds.GetActiveAsync())!.TokenEncrypted));
    }

    [AvaloniaFact]
    public async Task Startup_WithActiveGuild_LostAccess_RemovesEntryAndSelection()
    {
        var (vm, _) = await OpenPanelAsync(
            () => Credentials(HttpStatusCode.Forbidden, "{}"), loggedIn: true, activeGuild: true);
        await WaitUntilAsync(() => _http.Count(HttpMethod.Post, Clair + "/credentials") > 0, "żądanie poświadczeń");
        await Task.Delay(100);
        Pump();

        Assert.Null(vm.SelectedGuild);
        Assert.Null(SUStatsConfigViewModel.GlobalSelectedServer);
        Assert.Null(await _creds.GetActiveAsync());
        Assert.True(vm.IsLoggedIn);
    }
}

/// <summary>Atrapa HTTP: odpowiedzi per "METODA adres" (bez zapytania), brak trasy = 404. Zapisuje żądania z treścią.</summary>
internal sealed class DiscordRouteHandler : HttpMessageHandler
{
    internal sealed record Call(HttpMethod Method, string Url, string Body);

    private readonly object _gate = new();
    private readonly Dictionary<string, (HttpStatusCode Code, string Json)> _routes = new();
    private readonly List<Call> _requests = new();

    public IReadOnlyList<Call> Requests { get { lock (_gate) return _requests.ToList(); } }

    public void Json(HttpMethod method, string url, HttpStatusCode code, string json)
    {
        lock (_gate) _routes[method + " " + url] = (code, json);
    }

    public int Count(HttpMethod method, string url) => Requests.Count(r => r.Method == method && r.Url == url);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.GetLeftPart(UriPartial.Path);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        (HttpStatusCode Code, string Json) route;
        lock (_gate)
        {
            _requests.Add(new Call(request.Method, url, body));
            if (!_routes.TryGetValue(request.Method + " " + url, out route))
                route = (HttpStatusCode.NotFound, "{}");
        }
        return new HttpResponseMessage(route.Code)
        {
            Content = new StringContent(route.Json, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
    }
}

/// <summary>Listener bez gniazda TCP: zapisuje porty, a callback zgłasza test (<c>RaiseCodeReceived</c>/<c>RaiseErrorOccurred</c>).</summary>
internal sealed class FakeLoopbackListener : OAuthLoopbackListener
{
    public List<int> StartedPorts { get; } = new();

    /// <summary>Gdy ustawione, StartAsync od razu zgłasza ten błąd (jak zajęty port).</summary>
    public string? FailStartWith { get; set; }

    public override Task StartAsync(int port)
    {
        StartedPorts.Add(port);
        if (FailStartWith is { } error)
            RaiseErrorOccurred(error);
        return Task.CompletedTask;
    }
}

internal sealed class SilentDiagnostics : IDiagnosticsOutput
{
    public void Write(string line) { }
}
