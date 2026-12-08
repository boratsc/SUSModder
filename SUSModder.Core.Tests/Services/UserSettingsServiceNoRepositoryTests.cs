using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Gałąź bez repozytorium w UserSettingsService (SUS-48): odczyt zwraca domyślne,
/// zapis ląduje wyłącznie w cache instancji — nic nie trafia na dysk.
/// Chroni przed cichą utratą ustawień, gdyby Save wywołano przed SetDefaultRepository.
/// </summary>
public sealed class UserSettingsServiceNoRepositoryTests : IDisposable
{
    public UserSettingsServiceNoRepositoryTests() => UserSettingsService.ResetDefaultRepositoryForTests();

    public void Dispose() => UserSettingsService.ResetDefaultRepositoryForTests();

    [Fact]
    public void Load_WithoutRepository_ReturnsDefaults()
    {
        var settings = new UserSettingsService().LoadUserSettings();

        Assert.Equal(string.Empty, settings.Mode);
        Assert.Equal("dark", settings.Theme);
    }

    [Fact]
    public void Save_WithoutRepository_IsVisibleOnlyToSameInstance()
    {
        var first = new UserSettingsService();
        var changed = first.LoadUserSettings();
        changed.Mode = "epic";
        first.SaveUserSettings(changed);

        Assert.Equal("epic", first.LoadUserSettings().Mode);
        Assert.Equal(string.Empty, new UserSettingsService().LoadUserSettings().Mode);
    }
}
