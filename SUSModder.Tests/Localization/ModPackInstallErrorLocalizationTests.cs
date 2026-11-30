using System.Reflection;
using System.Runtime.CompilerServices;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Services.Localization;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.Localization;

public class ModPackInstallErrorLocalizationTests
{
    private const string ErrorCode = "mod_pack_full_mod_among_version_unresolved";
    private const string Key = "ModPacks.FullModAmongVersionUnresolved";
    private const string ModName = "Town of Us";
    private const string ModVersion = "5.4.0";

    [Theory]
    [InlineData("pl", "Nie udało się ustalić, z jaką wersją gry działa mod Town of Us (5.4.0). 1. Spróbuj zainstalować zestaw ponownie. 2. Jeśli dalej nie działa, napisz do autora zestawu.")]
    [InlineData("en", "Could not determine which game version Town of Us (5.4.0) works with. 1. Try installing the pack again. 2. If it still doesn't work, contact the pack author.")]
    public void UnresolvedVersionMessageFormatsModNameAndVersionInBothLocales(string culture, string expected)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = loc.GetFormatted(Key, ModName, ModVersion);

        Assert.Equal(expected, message);
        Assert.DoesNotContain(ErrorCode, message, StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", message, StringComparison.Ordinal);
        Assert.DoesNotContain("{1}", message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnresolvedVersionErrorUsesLocalizedMessageInsteadOfRawCode()
    {
        var vm = CreateViewModel(new FakeLocalizationService());
        var pack = new ModPack { ModName = ModName };

        var message = FormatError(vm, pack);

        Assert.Equal($"{Key}|{ModName},latest", message);
        Assert.DoesNotContain(ErrorCode, message, StringComparison.Ordinal);
    }

    private static MainWindowViewModel CreateViewModel(SUSModder.Core.Services.Localization.ILocalizationService localization)
    {
        var vm = (MainWindowViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
        SetField("_localizationService", localization);
        SetField("_userSettingsService", new UserSettingsService(new StubUserSettingsRepository()));
        return vm;

        void SetField(string name, object value) =>
            typeof(MainWindowViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, value);
    }

    private static string FormatError(MainWindowViewModel vm, ModPack pack)
    {
        var method = typeof(MainWindowViewModel).GetMethod(
            "FormatModPackErrorMessage",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (string)method.Invoke(vm, new object?[] { ErrorCode, pack })!;
    }

    private sealed class StubUserSettingsRepository : IUserSettingsRepository
    {
        public UserSettings LoadSettings() => new() { Mode = "steam", SettingsVersion = 1 };
        public void SaveSettings(UserSettings settings) { }
        public void UpdateSetting(string columnName, object value) { }
        public void UpdateSingleField(string column, object? value) { }
        public void ClearCache() { }
    }
}
