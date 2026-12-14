using System.Reflection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-38 faza 4: UserSettingsService i ModUpdateManager piszą do AppDiagnostics zamiast Debug.WriteLine.</summary>
[Collection("AppDiagnosticsStatic")]
public class ServicesDiagnosticsRoutingTests : IDisposable
{
    private readonly IDiagnosticsOutput? _previous = AppDiagnostics.Current;

    public void Dispose() => AppDiagnostics.Current = _previous;

    [Fact]
    public void UserSettingsService_LoadFailure_WritesToSink()
    {
        var sink = new BufferingDiagnosticsOutput();
        AppDiagnostics.Current = sink;

        Assert.Throws<IOException>(() => new UserSettingsService(new FailingRepository()).LoadUserSettings());

        Assert.Contains(sink.Lines, l => l.Contains("[UserSettingsService] Błąd wczytywania ustawień") && l.Contains("load failed"));
    }

    [Fact]
    public void UserSettingsService_LoadFailure_ThrowingSinkDoesNotMaskOriginalException()
    {
        AppDiagnostics.Current = new ThrowingSink();

        Assert.Throws<IOException>(() => new UserSettingsService(new FailingRepository()).LoadUserSettings());
    }

    [Fact]
    public void ModUpdateManager_HasModChanged_WritesToSink_AndSurvivesThrowingSink()
    {
        var local = new ModConfiguration { Id = 1, ModName = "Stara", ModVersion = "1.0" };
        var remote = new ModConfiguration { Id = 1, ModName = "Nowa", ModVersion = "2.0" };
        var hasChanged = typeof(ModUpdateManager).GetMethod("HasModChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var manager = new ModUpdateManager();

        var sink = new BufferingDiagnosticsOutput();
        AppDiagnostics.Current = sink;
        Assert.True((bool)hasChanged.Invoke(manager, [local, remote])!);
        Assert.Contains(sink.Lines, l => l.Contains("Version: '1.0'") && l.Contains("'2.0'"));

        AppDiagnostics.Current = new ThrowingSink();
        Assert.True((bool)hasChanged.Invoke(manager, [local, remote])!);
    }

    private sealed class ThrowingSink : IDiagnosticsOutput
    {
        public void Write(string line) => throw new InvalidOperationException("boom");
    }

    private sealed class FailingRepository : IUserSettingsRepository
    {
        public UserSettings LoadSettings() => throw new IOException("load failed");
        public void SaveSettings(UserSettings settings) { }
        public void UpdateSetting(string columnName, object value) { }
        public void UpdateSingleField(string column, object? value) { }
        public void ClearCache() { }
    }
}
