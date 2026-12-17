using System.Net;
using System.Text;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

public class ChangelogServiceDiagnosticsTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        private readonly bool _cancel;
        private readonly Exception? _throw;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        public StubHandler(bool cancel) { _responder = _ => throw new InvalidOperationException(); _cancel = cancel; }
        public StubHandler(Exception toThrow) { _responder = _ => throw new InvalidOperationException(); _throw = toThrow; }

        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            // HttpClient zawija wyjątek handlera (async throw) — jak przy realnym timeoutcie.
            if (_throw != null) await Task.Yield();
            if (_cancel) await Task.Yield();
            if (_throw != null) throw _throw;
            if (_cancel) throw new TaskCanceledException("simulated timeout");
            return _responder(request);
        }
    }

    private sealed class RecordingSink : IDiagnosticsOutput
    {
        public List<string> Lines { get; } = new();
        public void Write(string line) => Lines.Add(line);
    }

    private sealed class ThrowingSink : IDiagnosticsOutput
    {
        public void Write(string line) => throw new InvalidOperationException("sink failure");
    }

    private static HttpResponseMessage Response(HttpStatusCode code, string body, string? reasonPhrase = null)
        => new(code)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            ReasonPhrase = reasonPhrase
        };

    private const string ValidReleaseJson =
        "{\"tag_name\":\"v3.0.0\",\"body\":\"## ✨ Nowe funkcje\\n- Item\",\"html_url\":\"https://example.test/releases/3.0.0\",\"published_at\":\"2026-01-02T03:04:05Z\"}";

    private static ChangelogService Create(StubHandler handler, IDiagnosticsOutput? sink)
        => new(sink, new HttpClient(handler));

    [Fact]
    public async Task NonSuccessStatus_ReturnsNull_AndLogsSafeStatusCode()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}", "8.8.8.8 secret"));
        var sink = new RecordingSink();

        var result = await Create(handler, sink).FetchFromGitHubAsync("example", "example");

        Assert.Null(result);
        Assert.Contains(sink.Lines, l => l.Contains("HTTP 404"));
        Assert.DoesNotContain(sink.Lines, l => l.Contains("8.8.8.8"));
        Assert.DoesNotContain(sink.Lines, l => l.Contains("Not Found"));
    }

    [Fact]
    public async Task EmptyBody_ReturnsNull_AndLogs()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.OK, "{\"tag_name\":\"v3.0.0\",\"body\":\"  \"}"));
        var sink = new RecordingSink();

        var result = await Create(handler, sink).FetchFromGitHubAsync("example", "example");

        Assert.Null(result);
        Assert.Contains(sink.Lines, l => l.Contains("body"));
    }

    [Fact]
    public async Task NetworkException_ReturnsNull_AndLogsCategory_WithoutMessage()
    {
        var handler = new StubHandler(new HttpRequestException("token SECRET-TOKEN-123 to 10.0.0.1"));
        var sink = new RecordingSink();

        var result = await Create(handler, sink).FetchFromGitHubAsync("example", "example");

        Assert.Null(result);
        Assert.Contains(sink.Lines, l => l.Contains("HttpRequestException"));
        Assert.DoesNotContain(sink.Lines, l => l.Contains("SECRET-TOKEN-123"));
        Assert.DoesNotContain(sink.Lines, l => l.Contains("10.0.0.1"));
    }

    [Fact]
    public async Task Cancellation_ReturnsNull_AndLogsCategory()
    {
        var handler = new StubHandler(cancel: true);
        var sink = new RecordingSink();

        var result = await Create(handler, sink).FetchFromGitHubAsync("example", "example");

        Assert.Null(result);
        Assert.Contains(sink.Lines, l => l.Contains("TaskCanceledException"));
    }

    [Fact]
    public async Task Success_ReturnsData_AndDoesNotLogErrors()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.OK, ValidReleaseJson));
        var sink = new RecordingSink();

        var result = await Create(handler, sink).FetchFromGitHubAsync("example", "example");

        Assert.NotNull(result);
        Assert.Equal("3.0.0", result!.Version);
        Assert.Equal("2026-01-02", result.Date);
        Assert.NotEmpty(result.Sections);
        Assert.Empty(sink.Lines);
    }

    [Fact]
    public async Task ThrowingSink_DoesNotChangeResult_OnSuccess()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.OK, ValidReleaseJson));

        var result = await Create(handler, new ThrowingSink()).FetchFromGitHubAsync("example", "example");

        Assert.NotNull(result);
        Assert.Equal("3.0.0", result!.Version);
    }

    [Fact]
    public async Task ThrowingSink_DoesNotChangeResult_OnFailure()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.InternalServerError, ""));

        var result = await Create(handler, new ThrowingSink()).FetchFromGitHubAsync("example", "example");

        Assert.Null(result);
    }

    [Fact]
    public async Task Diagnostics_DoNotContainUrl()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.NotFound, "{}"));
        var sink = new RecordingSink();

        await Create(handler, sink).FetchFromGitHubAsync("example", "example");

        Assert.NotEmpty(sink.Lines);
        Assert.DoesNotContain(sink.Lines, l => l.Contains("http://") || l.Contains("https://"));
        Assert.DoesNotContain(sink.Lines, l => l.Contains("example"));
    }

    [Fact]
    public async Task Dispose_DoesNotDisposeExternallyOwnedHttpClient()
    {
        var handler = new StubHandler(_ => Response(HttpStatusCode.OK, ValidReleaseJson));
        var httpClient = new HttpClient(handler);
        using (new ChangelogService(null, httpClient))
        {
            // Dispose w bloku using.
        }

        // Zewnętrzny klient nadal działa po Dispose serwisu.
        var response = await httpClient.GetAsync("https://example.test/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        httpClient.Dispose();
    }
}
