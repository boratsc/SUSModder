using System;
using System.Reflection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Localization;

// Testy na czas odczytu podmieniają statyczne UserSettingsService._defaultRepository.
[CollectionDefinition("Startup culture", DisableParallelization = true)]
public sealed class StartupCultureCollection;

/// <summary>
/// SUS-48: po inicjalizacji repo przy starcie zapisany, obsługiwany język jest stosowany do
/// istniejącego singletonu lokalizacji (utworzonego wcześniej przez splash jako PL), zanim
/// pojawi się ekran wyboru platformy i główne okno. Pusty/nieobsługiwany kod zostawia PL.
/// </summary>
[Collection("Startup culture")]
public class StartupCultureApplierTests
{
    private const string Key = "LanguageSelection.WindowTitle";

    [Theory]
    [InlineData("en")]
    [InlineData("pl")]
    public void SavedSupportedCultureIsAppliedToExistingService(string language)
    {
        var localization = new LocalizationService();
        Assert.Equal("pl", localization.CurrentCulture); // singleton utworzony wcześniej przez splash

        StartupCultureApplier.ApplySavedCulture(localization, language);

        Assert.Equal(language, localization.CurrentCulture);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("de")] // nieobsługiwany -> PL fallback, bez wyjątku
    public void EmptyOrUnsupportedCultureKeepsPolishFallback(string? language)
    {
        var localization = new LocalizationService();

        StartupCultureApplier.ApplySavedCulture(localization, language);

        Assert.Equal("pl", localization.CurrentCulture);
    }

    [Fact]
    public void LiveBindingReactsWhenAppliedLanguageIsEnglish()
    {
        var localization = new LocalizationService();
        var binding = LocalizeExtension.GetBinding(localization, Key);
        var polishValue = binding.Value;

        var notifications = 0;
        binding.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LocalizedBinding.Value))
                notifications++;
        };

        StartupCultureApplier.ApplySavedCulture(localization, "en");

        Assert.True(notifications >= 1); // CurrentCulture + pusty PropertyName -> binding się odświeża
        Assert.Equal(localization.Get(Key), binding.Value);
        Assert.NotEqual(polishValue, binding.Value); // EN różni się od PL dla tego klucza
    }

    /// <summary>
    /// Odtworzona kolejność: UserSettingsService czyta EN z atrapy repozytorium,
    /// a istniejący serwis lokalizacji przełącza język i powiadamia binding. Test nie uruchamia App.
    /// </summary>
    [Fact]
    public void StartupFlowAppliesSavedLanguageToServiceResolvedBeforeRepository()
    {
        var repository = new StubUserSettingsRepository(new UserSettings
        {
            Language = "en",
            Mode = "steam",
            SettingsVersion = 1
        });

        // 1) Splash: singleton lokalizacji powstaje jako PL, zanim repozytorium jest gotowe.
        var localization = new LocalizationService();
        Assert.Equal("pl", localization.CurrentCulture);
        var binding = LocalizeExtension.GetBinding(localization, Key);
        var polishValue = binding.Value;

        // 2) App: SetDefaultRepository, potem odczyt języka i zastosowanie jak w InitializeApplicationAsync.
        UserSettingsService.SetDefaultRepository(repository);
        try
        {
            var userSettingsService = new UserSettingsService();
            var currentLanguage = userSettingsService.LoadUserSettings().Language;
            Assert.Equal("en", currentLanguage);

            StartupCultureApplier.ApplySavedCulture(localization, currentLanguage);
        }
        finally
        {
            ResetDefaultRepository();
        }

        Assert.Equal("en", localization.CurrentCulture);
        Assert.Equal(localization.Get(Key), binding.Value);
        Assert.NotEqual(polishValue, binding.Value);
    }

    [Fact]
    public void StartupLocalizationOffUiThread_ChangesCultureThroughDispatcher()
    {
        // SUS-68: start na wątku roboczym zmienia kulturę dopiero w Dispatcherze, więc binding splasha
        // dostaje powiadomienie na wątku UI.
        var localization = new LocalizationService();
        var invoked = 0;

        App.PrepareStartupLocalizationOnUiThread(localization, "en",
            checkAccess: () => false,
            invoke: work => { invoked++; return work(); });

        Assert.Equal(1, invoked);
        Assert.Equal("en", localization.CurrentCulture);
    }

    [Fact]
    public void StartupLocalizationOnUiThread_DoesNotUseDispatcherInvoke()
    {
        var localization = new LocalizationService();

        App.PrepareStartupLocalizationOnUiThread(localization, "en",
            checkAccess: () => true,
            invoke: _ => throw new InvalidOperationException("Na wątku UI nie wolno kolejkować."));

        Assert.Equal("en", localization.CurrentCulture);
    }

    [Fact]
    public void ForceOnboardingClearsLanguageAndAppliesNothing()
    {
        // forceOnboarding czyści język do pustego przed odczytem — helper nic nie wymusza (PL fallback).
        var repository = new StubUserSettingsRepository(new UserSettings
        {
            Language = string.Empty,
            Mode = string.Empty,
            SettingsVersion = 1
        });

        UserSettingsService.SetDefaultRepository(repository);
        try
        {
            var userSettingsService = new UserSettingsService();
            var currentLanguage = userSettingsService.LoadUserSettings().Language;
            var localization = new LocalizationService();
            StartupCultureApplier.ApplySavedCulture(localization, currentLanguage);

            Assert.Equal("pl", localization.CurrentCulture);
        }
        finally
        {
            ResetDefaultRepository();
        }
    }

    [Fact]
    public void LocalizationResourcesExposePolishAndEnglish()
    {
        var localization = new LocalizationService();
        Assert.True(localization.IsCultureAvailable("pl"));
        Assert.True(localization.IsCultureAvailable("en"));
        Assert.False(localization.IsCultureAvailable("de"));

        var pl = localization.Get(Key);
        localization.ChangeCulture("en");
        Assert.NotEqual(pl, localization.Get(Key)); // klucz faktycznie różni się między PL i EN
    }

    private sealed class StubUserSettingsRepository : IUserSettingsRepository
    {
        private UserSettings _settings;
        public StubUserSettingsRepository(UserSettings settings) => _settings = settings;
        public UserSettings LoadSettings() => _settings;
        public void SaveSettings(UserSettings settings) => _settings = settings;
        public void UpdateSetting(string columnName, object value) { }
        public void UpdateSingleField(string column, object? value) { }
        public void ClearCache() { }
    }

    // Reset statycznego domyślnego repo (internal do Core) przez refleksję, aby nie zmieniać Core.
    private static void ResetDefaultRepository()
    {
        typeof(UserSettingsService)
            .GetMethod("ResetDefaultRepositoryForTests", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null);
    }
}
