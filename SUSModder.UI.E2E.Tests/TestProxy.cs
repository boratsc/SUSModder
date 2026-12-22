using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Lokalne proxy HTTPS (CONNECT) dla aplikacji pod testem (HTTPS_PROXY). Failing = true odrzuca nowe tunele
/// i zrywa otwarte (HttpClient trzyma połączenia w puli), co symuluje utratę sieci bez ruszania maszyny.
/// </summary>
public sealed class TestProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<TcpClient, byte> _open = new();
    private volatile bool _failing;
    private int _tunnels, _rejected;

    public TestProxy()
    {
        _listener.Start();
        _ = AcceptLoopAsync();
    }

    public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
    public int Tunnels => _tunnels;
    public int Rejected => _rejected;

    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>
    {
        ["HTTPS_PROXY"] = Url, ["HTTP_PROXY"] = Url, ["NO_PROXY"] = "",
    };

    public bool Failing
    {
        get => _failing;
        set
        {
            _failing = value;
            if (value)
                foreach (var client in _open.Keys) client.Close();
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            catch (Exception) { return; } // listener zatrzymany
            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var header = await ReadHeaderAsync(stream);
                var parts = header.Split(' ');
                if (parts.Length < 2 || parts[0] != "CONNECT" || _failing)
                {
                    Interlocked.Increment(ref _rejected);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                    return;
                }
                var hostPort = parts[1].Split(':');
                using var upstream = new TcpClient();
                await upstream.ConnectAsync(hostPort[0], int.Parse(hostPort[1]));
                Interlocked.Increment(ref _tunnels);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"));
                _open[client] = 0;
                _open[upstream] = 0;
                try
                {
                    var up = upstream.GetStream();
                    await Task.WhenAny(stream.CopyToAsync(up), up.CopyToAsync(stream));
                }
                finally
                {
                    _open.TryRemove(client, out _);
                    _open.TryRemove(upstream, out _);
                }
            }
            catch (Exception) { /* zerwany tunel albo klient: tak ma być w trybie awarii */ }
        }
    }

    private static async Task<string> ReadHeaderAsync(NetworkStream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (buffer.Count < 8192 && await stream.ReadAsync(one) == 1)
        {
            buffer.Add(one[0]);
            if (buffer.Count >= 4 && buffer[^1] == '\n' && buffer[^2] == '\r' && buffer[^3] == '\n' && buffer[^4] == '\r')
                break;
        }
        return Encoding.ASCII.GetString(buffer.ToArray()).Split("\r\n")[0];
    }

    public void Dispose()
    {
        _listener.Stop();
        foreach (var client in _open.Keys) client.Close();
    }
}
