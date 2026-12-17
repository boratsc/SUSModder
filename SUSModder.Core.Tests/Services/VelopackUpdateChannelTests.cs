using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

public sealed class VelopackUpdateChannelTests
{
    private sealed class FlakyRepository : InMemorySettingsRepository
    {
        public bool Fail = true;
        public FlakyRepository() => SaveSettings(new UserSettings { UpdateChannel = "beta", SettingsVersion = 1 });
        public override UserSettings LoadSettings() => Fail ? throw new IOException("database locked") : base.LoadSettings();
    }

    private sealed class Log : IDiagnosticsOutput
    {
        public readonly List<string> Lines = new();
        public void Write(string message) => Lines.Add(message);
    }

    [Fact]
    public async Task SettingsReadFailure_DoesNotInitializeOnFallbackChannel()
    {
        var repository = new FlakyRepository();
        var log = new Log();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ApiV2BaseUrl"] = "https://api.example.invalid" })
            .Build();
        using var service = new VelopackUpdateService("4.1.0", configuration, log, new UserSettingsService(repository));

        await Assert.ThrowsAnyAsync<Exception>(() => service.IsInstalledAsync());
        Assert.DoesNotContain(log.Lines, l => l.Contains("Initializing UpdateManager", StringComparison.Ordinal));

        repository.Fail = false;
        // Bez VelopackLocator (poza zainstalowaną aplikacją) konstruktor UpdateManager rzuca;
        // liczy się kanał, z którym inicjalizacja ruszyła po odzyskaniu ustawień.
        await Record.ExceptionAsync(() => service.IsInstalledAsync());

        Assert.Contains(log.Lines, l => l.Contains("Initializing UpdateManager", StringComparison.Ordinal) && l.Contains("channel: beta", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("release")]
    [InlineData("beta")]
    public void UpdateOptions_DoNotAllowDowngrade_AndKeepExplicitChannel(string channel)
    {
        var options = VelopackUpdateService.BuildUpdateOptions(channel);

        Assert.False(options.AllowVersionDowngrade);
        Assert.Equal(channel, options.ExplicitChannel);
    }
}
