using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using SUSModder.Views;
using Xunit;

namespace SUSModder.Tests.Data;

/// <summary>
/// Adapter statusu migracji (SUS-40) w FAKTYCZNEJ kolejności startu: start uruchamia bazę z adapterem
/// już po przygotowaniu języka (koordynator w Core), więc adapter renderuje tekst z zasobów aplikacji.
/// Testy nie tworzą okna (brak Avalonii), nie dotykają %APPDATA%, sieci ani bazy. Język to wybór
/// użytkownika (atrapa serwisu), nie kultura systemu.
/// </summary>
[Collection("Presentations")]
public sealed class MigrationConsoleAdapterTests
{
    // Bufor konsoli jest statyczny (współdzielony, także z innymi testami) – start od czystej karty.
    public MigrationConsoleAdapterTests() => ConsoleWindow.ClearBacklog();

    [Fact]
    public void Adapter_IsBothDiagnosticsOutputAndMigrationStatusLog()
    {
        var adapter = new DatabaseMigrationConsoleOutput();
        Assert.IsAssignableFrom<IDiagnosticsOutput>(adapter);
        Assert.IsAssignableFrom<IMigrationStatusLog>(adapter);
    }

    [Theory]
    [InlineData("pl", "wersja 2", "version 2")]
    [InlineData("en", "version 2", "wersja 2")]
    public void WriteThenFlush_RendersInChosenLanguage_ExactlyOnce(string language, string expected, string forbidden)
    {
        CultureInfo.CurrentUICulture = new CultureInfo("pl-PL"); // wybór aplikacji wygrywa z systemem
        var adapter = new DatabaseMigrationConsoleOutput();
        adapter.Write(MigrationDiagnosticCodes.Succeeded(2));
        adapter.Write(MigrationDiagnosticCodes.Failed(3));

        adapter.Flush(new StubLocalization(language));
        adapter.Flush(new StubLocalization(language)); // drugi flush nie duplikuje

        var entries = ConsoleWindow.GetBacklogSnapshot();
        Assert.Single(entries, e => e.Level == LogLevel.Info && e.Text.Contains(expected, StringComparison.Ordinal));
        var error = Assert.Single(entries, e => e.Level == LogLevel.Error);
        Assert.True(error.Text.Contains(language == "en" ? "version 3" : "wersji 3", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, e => e.Text.Contains(forbidden, StringComparison.Ordinal));
        Assert.DoesNotContain(entries, e => e.Text.Contains("Migrated:", StringComparison.Ordinal)
                                            || e.Text.Contains("Failed:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("pl", "Aktualizacja bazy zakończona: wersja 2.")]
    [InlineData("en", "Database update finished: version 2.")]
    public void ResourceTexts_FromLocalizationFiles_AreUsed(string culture, string expected)
        => Assert.Equal(expected,
            DatabaseMigrationConsoleOutput.FormatFromResources(MigrationDiagnosticCodes.Succeeded(2), culture));

    [Fact]
    public void ResourceTexts_ComeFromShippedFiles_NotHardcodedCoreStrings()
    {
        Assert.Equal(Resource("pl", "DatabaseUpdate", "Started"),
            DatabaseMigrationConsoleOutput.FormatFromResources(MigrationDiagnosticCodes.MigrationStarted, "pl"));
        Assert.Equal(Resource("en", "DatabaseUpdate", "BootstrapFailed"),
            DatabaseMigrationConsoleOutput.FormatFromResources(MigrationDiagnosticCodes.BootstrapFailed, "en"));
        Assert.Equal(
            string.Format(Resource("pl", "DatabaseUpdate", "Failed"), 5),
            DatabaseMigrationConsoleOutput.FormatFromResources(MigrationDiagnosticCodes.Failed(5), "pl"));
        Assert.Equal(
            string.Format(Resource("en", "DatabaseUpdate", "Succeeded"), 2),
            DatabaseMigrationConsoleOutput.FormatFromResources(MigrationDiagnosticCodes.Succeeded(2), "en"));
    }

    [Fact]
    public void Flush_ErrorLevel_ComesFromCodeNotTranslation()
    {
        var adapter = new DatabaseMigrationConsoleOutput();
        adapter.Write(MigrationDiagnosticCodes.BootstrapFailed);

        adapter.Flush(new StubLocalization("en"));

        var entry = Assert.Single(ConsoleWindow.GetBacklogSnapshot(), e => e.Level == LogLevel.Error);
        Assert.Contains("Preparing the database failed.", entry.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void StartupFailure_BeforeFlush_LeavesNoMisleadingEntry()
    {
        // Start zawiódł, zanim przygotowano język: nic nie trafiło do konsoli, więc użytkownik nie widzi
        // polskiego wpisu w złym języku. Informacja o błędzie startu idzie osobno do error.log.
        var adapter = new DatabaseMigrationConsoleOutput();
        adapter.Write(MigrationDiagnosticCodes.Failed(5));

        Assert.Empty(ConsoleWindow.GetBacklogSnapshot());
    }

    [Fact]
    public void WriteAfterFlush_IsRenderedImmediately_WithoutDuplicatingEarlier()
    {
        var adapter = new DatabaseMigrationConsoleOutput();
        adapter.Write(MigrationDiagnosticCodes.Succeeded(2));
        adapter.Flush(new StubLocalization("en"));

        adapter.Write(MigrationDiagnosticCodes.Succeeded(4)); // np. ponowna rejestracja/restart serwisu

        var entries = ConsoleWindow.GetBacklogSnapshot();
        Assert.Single(entries, e => e.Text.Contains("version 2", StringComparison.Ordinal));
        Assert.Single(entries, e => e.Text.Contains("version 4", StringComparison.Ordinal));
    }

    [Fact]
    public void ConcurrentWriteAndFlush_RendersEachStatusExactlyOnce()
    {
        var adapter = new DatabaseMigrationConsoleOutput();
        var codes = new List<string> { MigrationDiagnosticCodes.MigrationStarted };
        for (var version = 2; version <= 12; version++)
            codes.Add(MigrationDiagnosticCodes.Succeeded(version));

        var writer = Task.Run(() => codes.ForEach(c => adapter.Write(c)));
        var flusher = Task.Run(() => adapter.Flush(new StubLocalization("pl")));
        Task.WaitAll(writer, flusher);

        var entries = ConsoleWindow.GetBacklogSnapshot();
        // Każda wersja 2–12 dokładnie raz, niezależnie od tego, czy zapis wyprzedził flush.
        for (var version = 2; version <= 12; version++)
            Assert.Single(entries, e => e.Text.EndsWith($"wersja {version}.", StringComparison.Ordinal));
    }

    [Fact]
    public void Backlog_IsBounded_WhenManyStatusesArriveBeforeLanguageChoice()
    {
        var adapter = new DatabaseMigrationConsoleOutput();
        for (var version = 2; version <= 24; version++)
            adapter.Write(MigrationDiagnosticCodes.Succeeded(version));
        for (var i = 0; i < 500; i++)
            adapter.Write(MigrationDiagnosticCodes.Succeeded(2)); // powtórki ponad granicę

        adapter.Flush(new StubLocalization("pl"));

        // Ograniczona kolejka: stare wpisy wypadają, najnowsze są renderowane. Nic nie wycieka.
        var entries = ConsoleWindow.GetBacklogSnapshot();
        Assert.NotEmpty(entries);
        Assert.True(entries.Length <= 64, $"wpisów: {entries.Length}");
    }

    [Fact]
    public void StatusesCarryNoSensitiveContent()
    {
        var adapter = new DatabaseMigrationConsoleOutput();
        adapter.Write(MigrationDiagnosticCodes.Failed(3));
        adapter.Flush(new StubLocalization("en"));

        var text = Assert.Single(ConsoleWindow.GetBacklogSnapshot()).Text;
        Assert.DoesNotContain("Exception", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\\\", text);        // żadnych ścieżek Windows
        Assert.DoesNotContain("Secret", text, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => ConsoleWindow.ClearBacklog();

    /// <summary>Tekst z prawdziwego pliku zasobów aplikacji (nie kopia w teście).</summary>
    private static string Resource(string culture, params string[] path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "SUSModder", "Localization", culture + ".json");
            if (File.Exists(candidate))
            {
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(candidate));
                var element = document.RootElement;
                foreach (var part in path)
                    element = element.GetProperty(part);
                return element.GetString()!;
            }
            directory = directory.Parent;
        }

        throw new InvalidOperationException("Nie znaleziono SUSModder/Localization/" + culture + ".json");
    }

    private sealed class StubLocalization : ILocalizationService
    {
        private readonly LocalizationService _resource;

        public StubLocalization(string culture)
        {
            _resource = new LocalizationService();
            _resource.ChangeCulture(culture);
            CurrentCulture = culture;
        }

        public string CurrentCulture { get; }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public string Get(string key) => _resource.Get(key);
        public string GetFormatted(string key, params object[] args) => _resource.GetFormatted(key, args);
        public void ChangeCulture(string culture) { }
        public bool IsCultureAvailable(string culture) => true;
        public IEnumerable<string> GetAvailableCultures() => new[] { "pl", "en" };
    }
}
