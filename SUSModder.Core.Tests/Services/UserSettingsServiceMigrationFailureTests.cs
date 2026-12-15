using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-68: błąd zapisu migracji ustawień nie zamyka aplikacji i nie gubi ustawień.</summary>
[Collection("AppDiagnosticsStatic")]
public sealed class UserSettingsServiceMigrationFailureTests : IDisposable
{
    private readonly IDiagnosticsOutput? _previous = AppDiagnostics.Current;

    public void Dispose() => AppDiagnostics.Current = _previous;

    private sealed class FailingSaveRepository : InMemorySettingsRepository
    {
        public int SaveAttempts { get; private set; }

        public override void SaveSettings(UserSettings settings)
        {
            SaveAttempts++;
            throw new IOException("dysk tylko do odczytu");
        }
    }

    [Fact]
    public void LoadUserSettings_MigrationSaveFails_ReturnsSettingsLogsAndDoesNotPersistVersion()
    {
        var sink = new RecordingDiagnosticsOutput();
        AppDiagnostics.Current = sink;
        var repository = new FailingSaveRepository();
        var stored = repository.LoadSettings();
        stored.SettingsVersion = 0;
        stored.MinimizeToTray = false;
        stored.ModListSort = "NameAsc";

        var loaded = new UserSettingsService(repository).LoadUserSettings();

        Assert.Equal("NameAsc", loaded.ModListSort);      // ustawienia użytkownika nie przepadły
        Assert.True(loaded.MinimizeToTray);               // migracja zastosowana w pamięci na tę sesję
        Assert.Equal(1, repository.SaveAttempts);
        Assert.Equal(0, stored.SettingsVersion);          // baza nadal ze starą wersją: migracja powtórzy się
        Assert.Contains(sink.Lines, l => l.Contains("Błąd migracji ustawień"));
    }
}
