using SUSModder.Core.Data;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Data;

public class UserSettingsConcurrencyTests
{
    [Fact]
    public async Task ChatAnchored_DefaultsToFalse_AndRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            Assert.False(repository.LoadSettings().ChatAnchored);
            var settings = repository.LoadSettings();
            settings.ChatAnchored = true;
            repository.SaveSettings(settings);
            repository.ClearCache();
            Assert.True(repository.LoadSettings().ChatAnchored);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Save_ComparesAgainstRawStoredValue_NotNormalizedDefault()
    {
        // Spacje w mod_list_sort są normalizowane do PopularityDesc; warunek zapisu musi jednak
        // porównać to, co leży w bazie, inaczej każda zmiana sortowania kończy się fałszywym konfliktem.
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            repository.UpdateSetting("mod_list_sort", "   ");
            repository.ClearCache();

            var settings = repository.LoadSettings();
            settings.ModListSort = "NameAsc";
            repository.SaveSettings(settings);
            repository.ClearCache();

            Assert.Equal("NameAsc", repository.LoadSettings().ModListSort);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleInstance_DoesNotReenableTelemetry(bool saveSnapshot)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var stale = first.LoadUserSettings();

            second.UpdateUserSetting(s => s.TelemetryEnabled = false);
            if (saveSnapshot)
            {
                stale.Theme = "light";
                first.SaveUserSettings(stale);
            }
            else
                first.UpdateUserSetting(s => s.Theme = "light");

            var actual = new UserSettingsRepository(secondDb).LoadSettings();
            Assert.False(actual.TelemetryEnabled);
            Assert.Equal("light", actual.Theme);
            Assert.False(first.LoadUserSettings().TelemetryEnabled);
            first.UpdateUserSetting(s => s.TelemetryEnabled = true);
            Assert.True(new UserSettingsRepository(secondDb).LoadSettings().TelemetryEnabled);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task StaleSnapshot_DoesNotOverwriteLegendarySelection()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var stale = first.LoadUserSettings();

            second.UpdateUserSetting(s =>
            {
                s.LegendaryUsePinned = false;
                s.LegendaryReleaseSource = "Heroic";
                s.LegendaryReleaseTag = "0.20.43";
                s.LegendaryReleaseAsset = "asset.exe";
                s.LegendaryReleaseSha256 = "hash";
            });
            stale.Theme = "light";
            first.SaveUserSettings(stale);

            var actual = new UserSettingsRepository(secondDb).LoadSettings();
            Assert.Equal("light", actual.Theme);
            Assert.False(actual.LegendaryUsePinned);
            Assert.Equal("Heroic", actual.LegendaryReleaseSource);
            Assert.Equal("0.20.43", actual.LegendaryReleaseTag);
            Assert.Equal("asset.exe", actual.LegendaryReleaseAsset);
            Assert.Equal("hash", actual.LegendaryReleaseSha256);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task StaleSnapshot_DoesNotOverwriteAnotherInstancesLanguage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var stale = first.LoadUserSettings();

            second.UpdateUserSetting(s => s.Language = "en");
            Assert.Equal("en", new UserSettingsRepository(secondDb).LoadSettings().Language);
            stale.Theme = "light";
            first.SaveUserSettings(stale);

            var actual = new UserSettingsRepository(secondDb).LoadSettings();
            Assert.Equal("light", actual.Theme);
            Assert.Equal("en", actual.Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task StaleSnapshot_DoesNotOverwriteDirectFieldUpdate()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var stale = first.LoadUserSettings();

            var secondRepository = new UserSettingsRepository(secondDb);
            secondRepository.UpdateSetting("active_sustats_guild_id", "guild-123");
            Assert.Equal("guild-123", new UserSettingsRepository(secondDb).LoadSettings().ActiveSustatsGuildId);
            stale.Theme = "light";
            first.SaveUserSettings(stale);

            var actual = new UserSettingsRepository(secondDb).LoadSettings();
            Assert.Equal("light", actual.Theme);
            Assert.Equal("guild-123", actual.ActiveSustatsGuildId);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task StaleSnapshot_ConflictingLanguageChangeDoesNotOverwriteNewValue()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var stale = first.LoadUserSettings();

            second.UpdateUserSetting(s => s.Language = "en");
            Assert.Equal("en", new UserSettingsRepository(secondDb).LoadSettings().Language);
            stale.Language = "pl";
            Assert.ThrowsAny<Exception>(() => first.SaveUserSettings(stale));
            Assert.Equal("en", new UserSettingsRepository(secondDb).LoadSettings().Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task TwoSnapshotsFromOneService_PreserveIndependentChanges()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var service = new UserSettingsService(new UserSettingsRepository(db));
            var first = service.LoadUserSettings();
            var second = service.LoadUserSettings();

            first.Language = "en";
            service.SaveUserSettings(first);
            Assert.Equal("en", new UserSettingsRepository(db).LoadSettings().Language);
            second.Theme = "light";
            service.SaveUserSettings(second);

            var actual = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("light", actual.Theme);
            Assert.Equal("en", actual.Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task MissingBaseline_FailsClosed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            Assert.Throws<InvalidOperationException>(() => repository.SaveSettings(
                new SUSModder.Core.Configuration.UserSettings { Language = "en" }));
            Assert.NotEqual("en", repository.LoadSettings().Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task MissingSettingsRow_IsInitializedWithoutOverwritingExistingData()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            using (var command = db.GetConnection().CreateCommand())
            {
                command.CommandText = "DELETE FROM user_settings WHERE id = 1;";
                command.ExecuteNonQuery();
            }

            var repository = new UserSettingsRepository(db);
            var settings = repository.LoadSettings();
            settings.Language = "en";
            repository.SaveSettings(settings);
            Assert.Equal("en", new UserSettingsRepository(db).LoadSettings().Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task SaveSettings_WhitespaceSortUsesDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            var seeded = repository.LoadSettings();
            seeded.ModListSort = "NameAsc"; // wartość niedomyślna, żeby reset był widoczny
            repository.SaveSettings(seeded);
            var settings = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("NameAsc", settings.ModListSort);
            settings.ModListSort = "   ";
            repository.SaveSettings(settings);
            Assert.Equal("PopularityDesc", new UserSettingsRepository(db).LoadSettings().ModListSort);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task SaveSettings_NullThemeUsesDefaultWithoutLosingOtherChanges()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            var seeded = repository.LoadSettings();
            seeded.Theme = "light"; // wartość niedomyślna, żeby reset był widoczny
            repository.SaveSettings(seeded);
            var settings = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("light", settings.Theme);
            settings.Theme = null!;
            settings.Language = "en";
            repository.SaveSettings(settings);
            var actual = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("dark", actual.Theme);
            Assert.Equal("en", actual.Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task SaveSettings_NullUpdateChannelUsesDefaultWithoutLosingOtherChanges()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            var seeded = repository.LoadSettings();
            seeded.UpdateChannel = "beta"; // wartość niedomyślna, żeby reset był widoczny
            repository.SaveSettings(seeded);
            var settings = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("beta", settings.UpdateChannel);
            settings.UpdateChannel = null!;
            settings.Language = "en";
            repository.SaveSettings(settings);
            var actual = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("release", actual.UpdateChannel);
            Assert.Equal("en", actual.Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task SaveSettings_NullTextFieldsRetainPreviousNormalization()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            var seeded = repository.LoadSettings();
            seeded.Language = "en";
            seeded.Mode = "Full";
            seeded.ModsInstallPath = "mods-seed";
            seeded.LegendaryReleaseTag = "tag-seed";
            repository.SaveSettings(seeded);
            var settings = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal("en", settings.Language);
            settings.Language = null!;
            settings.Mode = null!;
            settings.ModsInstallPath = null!;
            settings.LegendaryReleaseTag = null!;
            settings.Theme = "light";
            repository.SaveSettings(settings);
            var actual = new UserSettingsRepository(db).LoadSettings();
            Assert.Equal(string.Empty, actual.Language);
            Assert.Equal(string.Empty, actual.Mode);
            Assert.Equal(string.Empty, actual.ModsInstallPath);
            Assert.Equal(string.Empty, actual.LegendaryReleaseTag);
            Assert.Equal("light", actual.Theme);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Conflict_NextLoadReturnsCurrentDatabaseValue()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var stale = first.LoadUserSettings();
            second.UpdateUserSetting(s => s.Language = "en");
            stale.Language = "pl";

            Assert.Throws<UserSettingsConflictException>(() => first.SaveUserSettings(stale));
            Assert.Equal("en", first.LoadUserSettings().Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task UnchangedSnapshotSave_NextLoadSeesExternalChange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var unchanged = first.LoadUserSettings();
            second.UpdateUserSetting(s => s.Language = "en");

            first.SaveUserSettings(unchanged);
            Assert.Equal("en", first.LoadUserSettings().Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ConcurrentConflictingWrites_OnlyOneSucceeds()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var firstCopy = first.LoadUserSettings();
            var secondCopy = second.LoadUserSettings();
            firstCopy.Language = "en";
            secondCopy.Language = "pl";
            using var start = new ManualResetEventSlim(false);
            Task<Exception?> Save(UserSettingsService service, SUSModder.Core.Configuration.UserSettings copy) => Task.Run(() =>
            {
                start.Wait();
                return Record.Exception(() => service.SaveUserSettings(copy));
            });
            var a = Save(first, firstCopy);
            var b = Save(second, secondCopy);
            start.Set();
            var results = await Task.WhenAll(a, b);

            Assert.Single(results, error => error == null);
            Assert.Single(results, error => error is UserSettingsConflictException);
            Assert.Contains(new UserSettingsRepository(firstDb).LoadSettings().Language, new[] { "en", "pl" });
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ConcurrentIndependentWrites_OnSharedConnection_PreserveBothChanges()
    {
        // Wyścig na wspólnym połączeniu ujawniał się rzadko (fałszywy konflikt), stąd wiele powtórzeń.
        for (var i = 0; i < 100; i++)
        {
            var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
            try
            {
                await using var db = new DatabaseService(path);
                await db.InitializeAsync();
                var first = new UserSettingsService(new UserSettingsRepository(db));
                var second = new UserSettingsService(new UserSettingsRepository(db));
                var firstCopy = first.LoadUserSettings();
                var secondCopy = second.LoadUserSettings();
                firstCopy.Language = "en";
                secondCopy.Theme = "light";
                using var start = new ManualResetEventSlim(false);
                var a = Task.Run(() => { start.Wait(); first.SaveUserSettings(firstCopy); });
                var b = Task.Run(() => { start.Wait(); second.SaveUserSettings(secondCopy); });
                start.Set();
                await Task.WhenAll(a, b);

                var actual = new UserSettingsRepository(db).LoadSettings();
                Assert.Equal("en", actual.Language);
                Assert.Equal("light", actual.Theme);
            }
            finally
            {
                try { File.Delete(path); } catch (IOException) { }
            }
        }
    }

    [Fact]
    public async Task ConcurrentUpdates_OnSharedConnection_LeaveConnectionConsistentForClose()
    {
        // SqliteConnection trzyma listę komend bez synchronizacji: CreateCommand/Dispose spoza locka
        // psuły ją, a Close() rzucał NullReferenceException (SUS-76). Stąd wiele szybkich iteracji.
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repo = new UserSettingsRepository(db);
            var workers = Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
            {
                for (var i = 0; i < 2000; i++)
                    repo.UpdateSetting("language", i % 2 == 0 ? "en" : "pl");
            }, TaskCreationOptions.LongRunning)).ToArray();
            await Task.WhenAll(workers);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task DirectFieldUpdate_ConflictsWithStaleChangeToSameField()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var service = new UserSettingsService(new UserSettingsRepository(firstDb));
            var stale = service.LoadUserSettings();

            new UserSettingsRepository(secondDb).UpdateSetting("language", "en");
            stale.Language = "pl";
            Assert.Throws<UserSettingsConflictException>(() => service.SaveUserSettings(stale));
            Assert.Equal("en", new UserSettingsRepository(secondDb).LoadSettings().Language);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task SqliteBaseline_IsNotSerializedToJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            var settings = repository.LoadSettings();
            settings.Language = "en";
            repository.SaveSettings(settings);
            var snapshot = new UserSettingsRepository(db).LoadSettings();

            var json = System.Text.Json.JsonSerializer.Serialize(snapshot);
            Assert.DoesNotContain("SqliteBaseline", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ConcurrentLegendarySelections_WithDisjointChanges_DoNotMix()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var firstDb = new DatabaseService(path);
            await firstDb.InitializeAsync();
            await using var secondDb = new DatabaseService(path);
            await secondDb.InitializeAsync();
            var first = new UserSettingsService(new UserSettingsRepository(firstDb));
            var second = new UserSettingsService(new UserSettingsRepository(secondDb));
            var stale = first.LoadUserSettings();
            second.UpdateUserSetting(s => s.LegendaryReleaseTag = "new-tag");
            stale.LegendaryReleaseSha256 = "old-selection-hash";

            Assert.Throws<UserSettingsConflictException>(() => first.SaveUserSettings(stale));
            var actual = new UserSettingsRepository(secondDb).LoadSettings();
            Assert.Equal("new-tag", actual.LegendaryReleaseTag);
            Assert.NotEqual("old-selection-hash", actual.LegendaryReleaseSha256);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task FailedSave_DoesNotMutateServiceOrRepositoryCache()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sus-settings-{Guid.NewGuid():N}.db");
        try
        {
            await using var db = new DatabaseService(path);
            await db.InitializeAsync();
            var repository = new UserSettingsRepository(db);
            var service = new UserSettingsService(repository);
            service.LoadUserSettings();
            using var command = db.GetConnection().CreateCommand();
            command.CommandText = "CREATE TRIGGER fail_settings BEFORE UPDATE ON user_settings BEGIN SELECT RAISE(FAIL, 'failed'); END;";
            command.ExecuteNonQuery();

            Assert.ThrowsAny<Exception>(() => service.UpdateUserSetting(s => s.LegendaryReleaseTag = "uncommitted"));
            Assert.Equal(string.Empty, service.LoadUserSettings().LegendaryReleaseTag);
            Assert.Equal(string.Empty, repository.LoadSettings().LegendaryReleaseTag);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
