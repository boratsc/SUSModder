using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

public class UserSettingsServiceLoadFailureTests
{
    [Fact]
    public void FailedLoad_DoesNotSaveOrCacheDefaults_AndRetryLoadsStoredSettings()
    {
        var repository = new FakeRepository { FailLoad = true };
        var service = new UserSettingsService(repository);
        var updated = false;

        Assert.Throws<IOException>(() => service.UpdateUserSetting(s => { updated = true; s.Theme = "light"; }));
        Assert.Throws<IOException>(() => service.LoadUserSettings());
        Assert.False(updated);
        Assert.Equal(0, repository.SaveCount);

        repository.FailLoad = false;
        Assert.Equal("stored-theme", service.LoadUserSettings().Theme);
        Assert.Equal(0, repository.SaveCount);
    }

    [Fact]
    public void FailedMigrationSave_KeepsLoadedSettings_AndNextStartRetriesMigration()
    {
        var repository = new FakeRepository { FailSave = true };
        repository.Settings.SettingsVersion = 0;

        // SUS-68: błąd zapisu migracji nie przerywa wczytania; ustawienia z bazy zostają.
        var settings = new UserSettingsService(repository).LoadUserSettings();
        Assert.Equal("stored-theme", settings.Theme);
        Assert.Equal(0, repository.SaveCount);
        Assert.Equal(0, repository.Settings.SettingsVersion);

        // Kolejny start (nowa instancja, zapis już działa) powtarza migrację i zapisuje wersję.
        repository.FailSave = false;
        var retried = new UserSettingsService(repository).LoadUserSettings();
        Assert.Equal("stored-theme", retried.Theme);
        Assert.Equal(1, retried.SettingsVersion);
        Assert.Equal(1, repository.SaveCount);
    }

    private sealed class FakeRepository : IUserSettingsRepository
    {
        public UserSettings Settings { get; private set; } = new() { SettingsVersion = 1, Theme = "stored-theme" };
        public bool FailLoad { get; set; }
        public bool FailSave { get; set; }
        public int SaveCount { get; private set; }

        public UserSettings LoadSettings() => FailLoad ? throw new IOException("load failed") : Settings;
        public void SaveSettings(UserSettings settings)
        {
            if (FailSave)
                throw new IOException("save failed");
            Settings = settings;
            SaveCount++;
        }
        public void UpdateSetting(string columnName, object value) => throw new NotSupportedException();
        public void UpdateSingleField(string column, object? value) => throw new NotSupportedException();
        public void ClearCache() { }
    }
}
