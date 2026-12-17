using System.Text.Json;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Repositories;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Configuration;

/// <summary>
/// SUS-38 (regresja): awaria zapisu error.log lub dostarczenia ścieżki do niego
/// nie może zastąpić pierwotnego błędu HTTP/timeout.
/// Atrapy: własny katalog źródła, własny temp root, fake transport, fałszywy token i log
/// będący istniejącym katalogiem w TempDirectory. Żadnej sieci, profilu, współdzielonego
/// AmongUsMods, prawdziwego error.log ani prawdziwego tokenu.
/// Wywołujemy internal przeciążenia z jawnymi zależnościami — bez statycznych override'ów.
/// </summary>
public sealed class ModConfigHandlerLogFailureTests : IDisposable
{
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF";
    private const string FakeToken = "fake-token-sus38"; // nigdy nie czytamy SecretProvider

    private readonly TempDirectory _temp = new("sus38-log-failure");
    private readonly ConfigRepository _repo;
    private readonly string _sourceDir;
    private readonly string _saveTempRoot;
    private readonly string _loadTempRoot;
    private readonly List<HttpClientHandler> _unusedHandlers = new();
    private int _logPathCalls;

    public ModConfigHandlerLogFailureTests()
    {
        _sourceDir = Path.Combine(_temp.Path, "Among Us");
        Directory.CreateDirectory(_sourceDir);
        File.WriteAllText(Path.Combine(_sourceDir, "settings.txt"), "atrapa konfiguracji");

        var configDir = Path.Combine(_temp.Path, "config");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "appsettings.json"), JsonSerializer.Serialize(new
        {
            Configuration = new
            {
                BaseUrl = "https://fake.invalid/",
                ApiPort = "3001",
                UploadEndpoint = "/api/upload",
                DownloadEndpoint = "/api/download"
            }
        }));
        _repo = new ConfigRepository(configDir);

        // Save czyści ten katalog w finally — musi być odrębny od źródła i logu.
        _saveTempRoot = Path.Combine(_temp.Path, "AmongUsMods");
        _loadTempRoot = Path.Combine(_temp.Path, "downloads");
        Directory.CreateDirectory(_loadTempRoot);
    }

    [Fact]
    public async Task SaveServerConfig_HttpFailure_WithUnavailableLog_SurfacesHttpError()
    {
        var failure = new HttpRequestException("symulowany błąd sieci (atrapa)");
        var handler = new ThrowingHandler(failure);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Save(handler, () => _temp.Path));

        Assert.Equal(1, handler.Calls);
        Assert.Same(failure, ex.InnerException);
    }

    [Fact]
    public async Task SaveServerConfig_HttpFailure_WithThrowingLogPathProvider_SurfacesHttpErrorAndCleansTempDir()
    {
        var failure = new HttpRequestException("symulowany błąd sieci (atrapa)");
        var handler = new ThrowingHandler(failure);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Save(handler, () => throw new InvalidOperationException("awaria ścieżki logu (atrapa)")));

        Assert.Equal(1, handler.Calls);
        Assert.Same(failure, ex.InnerException);
        Assert.False(Directory.Exists(_saveTempRoot));
    }

    [Fact]
    public async Task Control_SaveServerConfig_HttpFailure_WithWritableLog_SurfacesHttpError()
    {
        string logPath = Path.Combine(_temp.Path, "error.log");
        var handler = new ThrowingHandler(new HttpRequestException("symulowany błąd sieci (atrapa)"));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Save(handler, () => logPath));

        Assert.Equal(1, handler.Calls);
        Assert.Contains("symulowany błąd sieci (atrapa)", ex.Message);
        Assert.True(File.Exists(logPath));
    }

    [Fact]
    public async Task LoadServerConfig_Timeout_WithUnavailableLog_SurfacesTimeout()
    {
        var failure = new TaskCanceledException("symulowany timeout (atrapa)");
        var handler = new ThrowingHandler(failure);

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => Load(handler, () => _temp.Path));

        Assert.Equal(1, handler.Calls);
        Assert.Same(failure, ex.InnerException);
    }

    [Fact]
    public async Task SaveServerConfig_Timeout_WithUnavailableLog_SurfacesTimeoutAndCleansTempDir()
    {
        var failure = new TaskCanceledException("symulowany timeout (atrapa)");
        var handler = new ThrowingHandler(failure);

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => Save(handler, UnavailableLogPath));

        Assert.Equal(1, handler.Calls);
        Assert.Same(failure, ex.InnerException);
        Assert.Equal(1, _logPathCalls);
        Assert.False(Directory.Exists(_saveTempRoot));
    }

    [Fact]
    public async Task LoadServerConfig_HttpFailure_WithUnavailableLog_SurfacesHttpError()
    {
        var failure = new HttpRequestException("symulowany błąd sieci (atrapa)");
        var handler = new ThrowingHandler(failure);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => Load(handler, UnavailableLogPath));

        Assert.Equal(1, handler.Calls);
        Assert.Same(failure, ex.InnerException);
        Assert.Equal(1, _logPathCalls);
        Assert.Empty(Directory.GetFiles(_loadTempRoot));
    }

    [Fact]
    public async Task SaveServerConfig_UnexpectedFailure_WithUnavailableLog_RethrowsSameExceptionAndCleansTempDir()
    {
        // Save pobiera token przed wewnętrznym try — wyjątek musi przyjść z transportu wewnątrz try.
        var failure = new InvalidOperationException("awaria transportu (atrapa)");
        var handler = new ThrowingHandler(failure);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Save(handler, UnavailableLogPath));

        Assert.Same(failure, ex);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, _logPathCalls);
        Assert.False(Directory.Exists(_saveTempRoot));
    }

    [Fact]
    public async Task LoadServerConfig_UnexpectedFailure_WithUnavailableLog_RethrowsSameException()
    {
        var failure = new InvalidOperationException("awaria tokenu (atrapa)");
        var handler = new ThrowingHandler(new HttpRequestException("nie powinno być użyte"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Load(handler, UnavailableLogPath, () => throw failure));

        Assert.Same(failure, ex);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(1, _logPathCalls);
        Assert.Empty(Directory.GetFiles(_loadTempRoot));
    }

    [Fact]
    public async Task Control_LoadServerConfig_Timeout_WithWritableLog_SurfacesTimeout()
    {
        string logPath = Path.Combine(_temp.Path, "error.log");
        var handler = new ThrowingHandler(new TaskCanceledException("symulowany timeout (atrapa)"));

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => Load(handler, () => logPath));

        Assert.Equal(1, handler.Calls);
        Assert.True(File.Exists(logPath));
        Assert.Contains("Przekroczono limit czasu podczas pobierania konfiguracji", File.ReadAllText(logPath));
    }

    private string UnavailableLogPath()
    {
        _logPathCalls++;
        return _temp.Path; // istniejący katalog zamiast pliku — zapis logu musi się nie udać
    }

    private HttpClient CreateClient(HttpMessageHandler transport, HttpClientHandler unused)
    {
        // Produkcja tworzy HttpClientHandler, ale atrapa transportu go nie używa — zamknij go samodzielnie.
        _unusedHandlers.Add(unused);
        return new HttpClient(transport);
    }

    private Task<string> Save(HttpMessageHandler handler, Func<string> logPathProvider) =>
        ModConfigHandler.SaveServerConfigAsync(
            _sourceDir,
            _saveTempRoot,
            _repo,
            new SilentInteraction(),
            unused => CreateClient(handler, unused),
            logPathProvider,
            () => FakeToken);

    private Task Load(
        HttpMessageHandler handler,
        Func<string> logPathProvider,
        Func<string>? downloadTokenProvider = null) =>
        ModConfigHandler.LoadServerConfigAsync(
            Hash,
            _loadTempRoot,
            _repo,
            unused => CreateClient(handler, unused),
            logPathProvider,
            downloadTokenProvider ?? (() => FakeToken));

    private sealed class SilentInteraction : IUserInteraction
    {
        public bool Confirm(string message, string title = "") => false;
        public void ShowInfo(string message, string title = "") { }
        public void ShowError(string message, string title = "") { }
        public string? Prompt(string message, string title = "") => null;
        public string? SelectFile(string filter, string initialDirectory = "") => null;
        public Task ShowInfoAsync(string message, string title = "") => Task.CompletedTask;
        public Task ShowErrorAsync(string message, string title = "") => Task.CompletedTask;
        public Task<bool> ShowConfirmAsync(string message, string title = "") => Task.FromResult(false);
        public Task<string?> ShowPromptAsync(string message, string title = "") => Task.FromResult<string?>(null);
        public Task<string?> ShowSelectFileDialogAsync(string filter, string initialDirectory = "") => Task.FromResult<string?>(null);
        public Task<bool> RunSteamQrDownloadAsync(SteamQrDownloadContext context) => Task.FromResult(false);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Exception _failure;

        public ThrowingHandler(Exception failure) => _failure = failure;

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromException<HttpResponseMessage>(_failure);
        }
    }

    public void Dispose()
    {
        foreach (var handler in _unusedHandlers)
            handler.Dispose();
        _temp.Dispose();
    }
}
