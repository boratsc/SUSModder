using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SUSModder.E2E.Tests.Network;

/// <summary>
/// SUS-39 (B17): token pobierania nie może trafić do innego originu przez przekierowanie. Kod produkcyjny
/// (ModManager, SteamVanillaProvider, ModConfigHandler) wkłada token do DefaultRequestHeaders klienta z domyślnym
/// handlerem (AllowAutoRedirect=true) i zakłada, że HttpClient zdejmuje Authorization przy przekierowaniu.
/// Te testy sprawdzają to założenie na prawdziwych gniazdach (dwa originy = dwa porty loopback), w obu stylach
/// dodawania nagłówka używanych w kodzie (Add, TryAddWithoutValidation), także dla tokena, który nie jest poprawnym
/// "schemat parametr". Testy pinują też zachowanie cookies: konsolidacja klientów HTTP (SUS-39) nie może go zmienić.
/// Ograniczenie: gałąź "tylko HTTPS" w ModDownloadOriginPolicy jest pokryta testami jednostkowymi; tu jest http,
/// bo serwer testowy nie ma zaufanego certyfikatu.
/// </summary>
public sealed class DownloadTokenRedirectTests
{
    private const string Token = "SECRET-TOKEN-123";

    public enum HeaderStyle { Add, TryAddWithoutValidation }

    [Theory]
    [InlineData(HeaderStyle.Add, "Bearer SECRET-TOKEN-123")]
    [InlineData(HeaderStyle.TryAddWithoutValidation, "Bearer SECRET-TOKEN-123")]
    [InlineData(HeaderStyle.TryAddWithoutValidation, "SECRET TOKEN:with=odd/chars+==")]
    [InlineData(HeaderStyle.TryAddWithoutValidation, "SECRET-TOKEN-123")]
    public async Task DefaultHandler_StripsAuthorizationOnCrossOriginRedirect(HeaderStyle style, string tokenValue)
    {
        await using var target = new RawHttpServer(_ => "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
        await using var origin = new RawHttpServer(_ =>
            $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{target.Port}/file\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        using var client = new HttpClient();
        AddAuthorization(client, style, tokenValue);

        using var response = await client.GetAsync($"http://127.0.0.1:{origin.Port}/start");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("authorization", origin.LastRequestHeaders().Keys); // pierwsze żądanie niesie token
        Assert.Equal(1, target.RequestCount);
        Assert.DoesNotContain("authorization", target.LastRequestHeaders().Keys);
        Assert.DoesNotContain(Token, target.LastRawRequest(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultHandler_StripsAuthorizationOnSameOriginRedirectToo()
    {
        await using var server = new RawHttpServer(req => req.Contains("GET /start")
            ? "HTTP/1.1 302 Found\r\nLocation: /final\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            : "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");

        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + Token);

        using var response = await client.GetAsync($"http://127.0.0.1:{server.Port}/start");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, server.RequestCount);
        Assert.DoesNotContain("authorization", server.LastRequestHeaders().Keys); // charakteryzacja: nawet w obrębie originu
    }

    [Fact]
    public async Task NoRedirectHandler_DoesNotFollow()
    {
        // IconAssetCache: AllowAutoRedirect=false, UseCookies=false. Przekierowanie wraca do wywołującego jako 3xx.
        await using var target = new RawHttpServer(_ => "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await using var origin = new RawHttpServer(_ =>
            $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{target.Port}/x\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + Token);

        using var response = await client.GetAsync($"http://127.0.0.1:{origin.Port}/start");

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(0, target.RequestCount);
    }

    [Fact]
    public async Task RedirectToUnreachableTarget_Throws()
    {
        // Cel przekierowania na https://127.0.0.1:1 (nikt nie nasłuchuje): pinujemy, że klient nie zwraca 200 ani nie
        // ponawia żądania do źródła.
        await using var origin = new RawHttpServer(_ =>
            "HTTP/1.1 302 Found\r\nLocation: https://127.0.0.1:1/x\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        using var client = new HttpClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + Token);

        // Połączenie z https://127.0.0.1:1 zawiedzie (nikt nie nasłuchuje); ważne, że wyjątek, a nie 200.
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://127.0.0.1:{origin.Port}/start"));
        Assert.Equal(1, origin.RequestCount);
    }

    [Fact]
    public async Task Cookies_DefaultClientKeepsThemPerInstance_SharedClientReplaysThem()
    {
        // Pin pod konsolidację HttpClient (SUS-39): domyślny handler ma CookieContainer, więc WSPÓLNY klient
        // odtworzyłby Set-Cookie z jednego pobrania w kolejnym. Osobne instancje (stan dzisiejszy) nie.
        await using var server = new RawHttpServer(req => req.Contains("GET /set")
            ? "HTTP/1.1 200 OK\r\nSet-Cookie: sid=abc; Path=/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            : "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var baseUrl = $"http://127.0.0.1:{server.Port}";

        using (var a = new HttpClient()) await a.GetAsync(baseUrl + "/set");
        using (var b = new HttpClient()) await b.GetAsync(baseUrl + "/other");
        Assert.DoesNotContain("cookie", server.LastRequestHeaders().Keys);

        using var shared = new HttpClient();
        await shared.GetAsync(baseUrl + "/set");
        await shared.GetAsync(baseUrl + "/other");
        Assert.Contains("sid=abc", server.LastRequestHeaders()["cookie"]);

        using var noCookies = new HttpClient(new HttpClientHandler { UseCookies = false });
        await noCookies.GetAsync(baseUrl + "/set");
        await noCookies.GetAsync(baseUrl + "/other");
        Assert.DoesNotContain("cookie", server.LastRequestHeaders().Keys);
    }

    private static void AddAuthorization(HttpClient client, HeaderStyle style, string value)
    {
        if (style == HeaderStyle.Add)
            client.DefaultRequestHeaders.Add("Authorization", value);
        else
            Assert.True(client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", value));
    }

    /// <summary>Minimalny serwer HTTP/1.1 na gnieździe: jedna odpowiedź na połączenie, zapamiętuje surowe żądania.</summary>
    private sealed class RawHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Func<string, string> _respond;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly List<string> _requests = [];

        public RawHttpServer(Func<string, string> respond)
        {
            _respond = respond;
            _listener.Start();
            _loop = Task.Run(AcceptLoop);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int RequestCount { get { lock (_requests) return _requests.Count; } }
        public string LastRawRequest() { lock (_requests) return _requests.Count == 0 ? "" : _requests[^1]; }

        public Dictionary<string, string> LastRequestHeaders()
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in LastRawRequest().Split("\r\n").Skip(1))
            {
                var i = line.IndexOf(':');
                if (i > 0) headers[line[..i].Trim().ToLowerInvariant()] = line[(i + 1)..].Trim();
            }
            return headers;
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { return; }
                _ = Task.Run(() => Handle(client));
            }
        }

        private async Task Handle(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var buf = new byte[16 * 1024];
                var sb = new StringBuilder();
                while (!sb.ToString().Contains("\r\n\r\n"))
                {
                    var n = await stream.ReadAsync(buf, _cts.Token);
                    if (n == 0) return;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                }
                var request = sb.ToString();
                lock (_requests) _requests.Add(request);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(_respond(request)), _cts.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { /* zamykanie */ }
            _cts.Dispose();
        }
    }
}
