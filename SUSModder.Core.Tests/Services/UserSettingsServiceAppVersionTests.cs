using SUSModder.Core.Configuration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Brak version.json: LoadAppVersion nie czyta appsettings.json (dawna migracja usunięta, SUS-48),
/// tylko tworzy domyślny AppVersion. Ścieżka przełączona szwem na katalog tymczasowy.
/// </summary>
public sealed class UserSettingsServiceAppVersionTests : IDisposable
{
    private readonly TempDirectory _tempDirectory = new("appversion");
    private readonly string _originalVersionFilePath = UserSettingsService.VersionFilePath;

    public UserSettingsServiceAppVersionTests()
    {
        UserSettingsService.VersionFilePath = Path.Combine(_tempDirectory.Path, "version.json");
    }

    [Fact]
    public void LoadAppVersion_WithoutVersionJson_ReturnsDefaultAndWritesIt()
    {
        var version = new UserSettingsService().LoadAppVersion();

        Assert.Equal(new AppVersion().CurrentVersion, version.CurrentVersion);
        Assert.True(File.Exists(UserSettingsService.VersionFilePath));
    }

    public void Dispose()
    {
        UserSettingsService.VersionFilePath = _originalVersionFilePath;
        _tempDirectory.Dispose();
    }
}
