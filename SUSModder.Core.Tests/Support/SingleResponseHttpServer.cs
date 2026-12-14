using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SUSModder.Core.Tests.Support;

internal sealed class SingleResponseHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serverTask;
    private readonly byte[] _body;
    private readonly IReadOnlyList<KeyValuePair<string, string>> _responseHeaders;

    public SingleResponseHttpServer(
        byte[] body,
        string path,
        IEnumerable<KeyValuePair<string, string>>? responseHeaders = null)
    {
        _body = body;
        _responseHeaders = responseHeaders?.ToArray() ?? [];
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Url = $"http://127.0.0.1:{port}{path}";
        _serverTask = Task.Run(ServeOnceAsync);
    }

    public string Url { get; }

    /// <summary>Surowy początek żądania HTTP (do asercji nagłówków); pusty, dopóki nie przyszło żądanie.</summary>
    public string RequestText { get; private set; } = string.Empty;

    private async Task ServeOnceAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
            await using var stream = client.GetStream();
            var buffer = new byte[1024];
            var read = await stream.ReadAsync(buffer, _cts.Token);
            RequestText = Encoding.ASCII.GetString(buffer, 0, read);
            var builder = new StringBuilder(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: application/octet-stream\r\n" +
                $"Content-Length: {_body.Length}\r\n");
            foreach (var (name, value) in _responseHeaders)
                builder.Append(name).Append(": ").Append(value).Append("\r\n");
            builder.Append("Connection: close\r\n\r\n");
            var headers = Encoding.ASCII.GetBytes(builder.ToString());
            await stream.WriteAsync(headers, _cts.Token);
            await stream.WriteAsync(_body, _cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { _serverTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _cts.Dispose();
    }
}
