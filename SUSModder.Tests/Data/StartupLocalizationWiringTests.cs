using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Data;

/// <summary>
/// Realna konfiguracja startu (SUS-40): DI, prawdziwy koordynator w Core i adapter dostają JEDNĄ instancję
/// serwisu lokalizacji, więc wybór języka w onboardingu obowiązuje widoki (które czytają DI przez
/// <c>App.GetService</c>). Baza żyje w katalogu tymczasowym, a atrapą jest tylko dostęp do profilu –
/// tak jak start czyta go przez repozytorium. Testy nie tworzą okna, nie dotykają %APPDATA%, sieci ani
/// prawdziwego profilu; podmieniony kontener DI jest przywracany w <c>finally</c>.
/// </summary>
[Collection("Presentations")]
public sealed class StartupLocalizationWiringTests
{
    [Theory]
    [InlineData("en", "pl-PL")] // EN wybrany, system polski: wybór aplikacji wygrywa
    [InlineData("pl", "en-US")] // PL wybrany, system angielski: fallback NIE idzie za systemem
    public void StartupAfterSuccessfulMigration_UsesOneServiceInstanceWithChosenLanguage(
        string chosenLanguage, string systemCulture)
    {
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo(systemCulture);
        try
        {
            using var temp = new TempDir();
            var dbPath = Path.Combine(temp.Path, "wiring.db");
            SeedMigratedDatabase(dbPath); // baza już w najnowszej wersji
            using var db = new DatabaseService(dbPath);
            var repo = new RecordingSettingsRepository(chosenLanguage); // jak profil: zapisany język
            ILocalizationService? shared = null;
            Task? run = null;

            using (UseTestContainer(localization =>
                   run = StartupMigrationCoordinator.RunAsync(
                       db, new DatabaseMigrationConsoleOutput(), repo,
                       getLanguage: () => repo.LoadSettings().Language,
                       prepareLocalization: language => App.PrepareStartupLocalization(localization, language),
                       languageForFallback: App.KnownLanguageHint(localization),
                       onLocalizationReady: service => shared = service)))
            {
                run!.GetAwaiter().GetResult(); // start dopiero po podmianie kontenera

                // Dokładnie JEDNA instancja serwisu (DI) – start nie tworzy drugiej.
                var fromDi = App.GetService<ILocalizationService>();
                Assert.Same(fromDi, shared);
                Assert.True(repo.LoadedAfterMigration);

                // Onboarding ustawia język na TYM SAMYM obiekcie, który widzą widoki.
                App.PrepareStartupLocalization(shared!, chosenLanguage);

                // Widok od razu mówi w wybranym języku (nie w języku systemu).
                Assert.Equal(chosenLanguage, App.GetService<ILocalizationService>().CurrentCulture);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public void DatabaseFailure_UsesPolishDefaultAndNeverReadsSettings()
    {
        var previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = new CultureInfo("en-US"); // system EN: nie może przesądzić o języku
        try
        {
            using var temp = new TempDir();
            using var db = new DatabaseService(Path.Combine(temp.Path, "broken.db")); // brak pliku: bootstrap by się udał
            var repo = new RecordingSettingsRepository("en");
            var original = new InvalidOperationException("baza nie do naprawienia");
            Exception? thrown = null;
            ILocalizationService? shared = null;
            Task? run = null;

            using (UseTestContainer(localization =>
                   run = StartupMigrationCoordinator.RunAsyncForTests(
                       db, new StubStatusLog(), () => throw original, // baza „pada” przed migracją
                       getLanguage: () => repo.LoadSettings().Language,
                       prepareLocalization: language => App.PrepareStartupLocalization(localization, language),
                       languageForFallback: App.KnownLanguageHint(localization),
                       onLocalizationReady: service => shared = service,
                       settingsRepository: repo)))
            {
                thrown = Capture(() => run!.GetAwaiter().GetResult());

                // Oryginalny błąd (nie zamaskowany) i żadnego odczytu profilu przed migracją.
                Assert.Same(original, thrown);
                Assert.Equal(0, repo.LoadCalls);

                // Serwis awaryjny to ta sama instancja z DI, w domyślnym polskim (nie w EN systemu).
                var fromDi = App.GetService<ILocalizationService>();
                Assert.Same(fromDi, shared);
                Assert.Equal("pl", App.GetService<ILocalizationService>().CurrentCulture);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    // --- pomoc -------------------------------------------------------------------------------

    /// <summary>
    /// Podmienia kontener DI aplikacji na minimalny z jedną instancją lokalizacji (jak <c>App.ConfigureServices</c>
    /// dla tego serwisu) i uruchamia <paramref name="run"/>. Oryginalny provider wraca w <c>Dispose</c>.
    /// </summary>
    private sealed class ContainerScope : IDisposable
    {
        private static readonly FieldInfo Field =
            typeof(App).GetField("_serviceProvider", BindingFlags.Static | BindingFlags.NonPublic)!;

        private readonly object? _previous;
        private readonly ServiceProvider _provider;

        public ContainerScope(Action<ILocalizationService> run)
        {
            _previous = Field.GetValue(null);
            _provider = new ServiceCollection()
                .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>()).Build())
                .AddSingleton<ILocalizationService>(_ => new LocalizationService())
                .BuildServiceProvider();
            Field.SetValue(null, _provider);
            run(_provider.GetRequiredService<ILocalizationService>());
        }

        public void Dispose()
        {
            Field.SetValue(null, _previous);
            _provider.Dispose();
        }
    }

    private static ContainerScope UseTestContainer(Action<ILocalizationService> run) => new(run);

    // Kontener startu: IConfiguration (bez AppSettings.Language → brak podpowiedzi) i lokalizacja jak w App.

    private static void SeedMigratedDatabase(string dbPath)
    {
        using (var db = new DatabaseService(dbPath))
            db.InitializeAsync().GetAwaiter().GetResult();
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE user_settings SET language = 'en' WHERE id = 1;";
        cmd.ExecuteNonQuery();
    }

    private static Exception? Capture(Action action)
    {
        try { action(); }
        catch (Exception ex) { return ex; }
        throw new Xunit.Sdk.XunitException("oczekiwano wyjątku");
    }

    private sealed class RecordingSettingsRepository(string language) : IUserSettingsRepository
    {
        private readonly UserSettings _settings = new() { Language = language };
        public int LoadCalls { get; private set; }
        public bool LoadedAfterMigration => LoadCalls > 0;

        public UserSettings LoadSettings()
        {
            LoadCalls++;
            return _settings;
        }

        public void SaveSettings(UserSettings settings) => throw new NotSupportedException();
        public void UpdateSetting(string columnName, object value) => throw new NotSupportedException();
        public void UpdateSingleField(string column, object? value) => throw new NotSupportedException();
        public void ClearCache() { }
    }

    private sealed class StubStatusLog : IMigrationStatusLog
    {
        public void Write(string line) { }
        public void Flush(ILocalizationService localization) { }
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SUSModder.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
