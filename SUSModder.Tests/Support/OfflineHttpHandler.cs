using System.Collections.Concurrent;
using System.Net;

namespace SUSModder.Tests.Support;

/// <summary>
/// Handler bez sieci: każde żądanie dostaje 503, chyba że ścieżka ma zaskryptowaną odpowiedź.
/// Zapisuje wszystkie żądania. Nie jest zwalniany ani nie rzuca po końcu testu, bo zadania
/// fire-and-forget z konstruktora VM mogą jeszcze działać po sprzątaniu.
/// </summary>
internal sealed class OfflineHttpHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<Uri> _requests = new();
    private readonly ConcurrentDictionary<string, Func<HttpResponseMessage>> _scripted = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<Uri> Requests => _requests.ToArray();

    /// <summary>Odpowiedź dla dokładnej ścieżki (np. "/api/v2/roles"), bez query.</summary>
    public void Script(string path, Func<HttpResponseMessage> response) => _scripted[path] = response;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? new Uri("about:blank");
        _requests.Enqueue(uri);

        var response = _scripted.TryGetValue(uri.AbsolutePath, out var factory)
            ? factory()
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
        return Task.FromResult(response);
    }
}
