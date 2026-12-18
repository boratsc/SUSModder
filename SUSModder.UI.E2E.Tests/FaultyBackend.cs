using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Lokalny pośrednik HTTP przed prawdziwym backendem (https://susmodder.app). Aplikacja dostaje go przez
/// SUSMODDER_API_V2_BASE_URL; żądania bez reguły idą 1:1 do backendu (przekierowania na CDN są wykonywane tutaj,
/// więc pobrania też przechodzą przez pośrednik). Reguły psują wybrane odpowiedzi: status, JSON, treść pliku.
/// Hits[nazwa reguły] mówi, czy reguła zadziałała (test bez trafienia niczego nie sprawdził).
/// </summary>
public sealed class FaultyBackend : IAsyncDisposable
{
    private const string Upstream = "https://susmodder.app";
    private readonly WebApplication _app;
    private readonly List<Rule> _rules = new();
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = false });

    public ConcurrentDictionary<string, int> Hits { get; } = new();

    /// <summary>Wszystkie żądania aplikacji ("METHOD ścieżka" po /api/v2/), np. do sprawdzenia, że nie było ponownego wysłania.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();
    public string BaseUrl { get; }

    private sealed record Rule(string Name, Func<HttpRequest, bool> Match, Func<HttpContext, Task<bool>>? Replace,
        Func<JsonNode, JsonNode>? RewriteJson, Func<byte[], byte[]>? RewriteBytes);

    public FaultyBackend()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.Run(HandleAsync);
        _app.StartAsync().GetAwaiter().GetResult();
        BaseUrl = _app.Urls.First().TrimEnd('/') + "/api/v2";
    }

    public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>
    {
        ["SUSMODDER_API_V2_BASE_URL"] = BaseUrl, // SUSModder.Core.Api.ApiV2BaseUrlOverride
    };

    /// <summary>Odpowiedź z danym statusem zamiast backendu dla ścieżek zawierających fragment (po /api/v2/).</summary>
    public FaultyBackend Fail(string name, string pathContains, HttpStatusCode status) =>
        Fail(name, r => Path(r).Contains(pathContains, StringComparison.OrdinalIgnoreCase), status);

    public FaultyBackend Fail(string name, Func<HttpRequest, bool> match, HttpStatusCode status) => Add(new Rule(name, match,
        async ctx => { ctx.Response.StatusCode = (int)status; await ctx.Response.WriteAsync("{\"error\":{\"code\":\"E2E_FAULT\",\"message\":\"injected\"}}"); return true; }, null, null));

    /// <summary>Podmienia każdą wartość tekstową równą <paramref name="from"/> w całym drzewie JSON.</summary>
    public static JsonNode ReplaceStrings(JsonNode node, string from, string to)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var text) && text == from) o[key] = to;
                    else if (o[key] is { } child) ReplaceStrings(child, from, to);
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var text) && text == from) a[i] = to;
                    else if (a[i] is { } child) ReplaceStrings(child, from, to);
                break;
        }
        return node;
    }

    /// <summary>Ustawia właściwość o danej nazwie na każdym poziomie drzewa JSON (null usuwa wartość).</summary>
    public static JsonNode SetEverywhere(JsonNode node, string property, Func<JsonNode?, JsonNode?> value)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                    if (key == property) o[key] = value(o[key]?.DeepClone());
                    else if (o[key] is { } child) SetEverywhere(child, property, value);
                break;
            case JsonArray a:
                foreach (var child in a) if (child != null) SetEverywhere(child, property, value);
                break;
        }
        return node;
    }

    /// <summary>Zmiana JSON odpowiedzi backendu (np. zła wersja vanilli, zły SHA256, brak pól).</summary>
    public FaultyBackend RewriteJson(string name, Func<HttpRequest, bool> match, Func<JsonNode, JsonNode> rewrite) =>
        Add(new Rule(name, match, null, rewrite, null));

    /// <summary>Zmiana treści pobieranego pliku (np. uszkodzone archiwum z CDN).</summary>
    public FaultyBackend RewriteBytes(string name, string pathContains, Func<byte[], byte[]> rewrite) =>
        Add(new Rule(name, r => Path(r).Contains(pathContains, StringComparison.OrdinalIgnoreCase), null, null, rewrite));

    public static string Path(HttpRequest r) => (r.Path.Value ?? "").Replace("/api/v2/", "", StringComparison.OrdinalIgnoreCase).TrimStart('/');

    /// <summary>Usuwa regułę (np. "backend wrócił" przed ponowieniem).</summary>
    public FaultyBackend Remove(string name) { lock (_rules) _rules.RemoveAll(r => r.Name == name); return this; }

    private FaultyBackend Add(Rule rule) { lock (_rules) _rules.Add(rule); return this; }

    private async Task HandleAsync(HttpContext ctx)
    {
        Requests.Enqueue($"{ctx.Request.Method} {Path(ctx.Request)}");
        Rule? rule;
        lock (_rules) rule = _rules.FirstOrDefault(r => r.Match(ctx.Request));
        if (rule != null) Hits.AddOrUpdate(rule.Name, 1, (_, n) => n + 1);
        if (rule?.Replace != null && await rule.Replace(ctx)) return;

        using var upstream = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), Upstream + ctx.Request.Path + ctx.Request.QueryString);
        foreach (var (key, value) in ctx.Request.Headers)
            if (!key.Equals("Host", StringComparison.OrdinalIgnoreCase) && !key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                upstream.Headers.TryAddWithoutValidation(key, value.ToArray());
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            var body = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(body);
            upstream.Content = new ByteArrayContent(body.ToArray());
            foreach (var (key, value) in ctx.Request.Headers)
                if (key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                    upstream.Content.Headers.TryAddWithoutValidation(key, value.ToArray());
        }

        using var response = await Client.SendAsync(upstream, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
        ctx.Response.StatusCode = (int)response.StatusCode;
        foreach (var (key, value) in response.Headers.Concat(response.Content.Headers))
            if (!key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && !key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                ctx.Response.Headers[key] = value.ToArray();

        if (rule?.RewriteJson == null && rule?.RewriteBytes == null)
        {
            await response.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
            return;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(ctx.RequestAborted);
        if (rule.RewriteJson != null && JsonNode.Parse(bytes) is { } json)
            bytes = System.Text.Encoding.UTF8.GetBytes(rule.RewriteJson(json).ToJsonString());
        if (rule.RewriteBytes != null)
            bytes = rule.RewriteBytes(bytes);
        // Zmieniona treść: ETag backendu przestaje pasować, a aplikacja nie może trzymać jej jako aktualnej kopii.
        ctx.Response.Headers.Remove("ETag");
        ctx.Response.ContentLength = bytes.Length;
        await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
