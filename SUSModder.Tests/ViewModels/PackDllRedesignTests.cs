using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Services.Localization;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// E4 (zestawy i DLL jako listy): badge, podtytuł i liczniki wiersza zestawu
/// na istniejących stanach ModInstanceItem. Każdy test jawnie ustawia polskie etykiety
/// (polski fallback), więc wynik nie zależy od języka ustawionego przez inny test.
/// </summary>
public class PackDllRedesignTests : IDisposable
{
    public PackDllRedesignTests()
    {
        // Globalny statyczny serwis ModInstanceItem może zostać przestawiony na EN przez inny test równoległy.
        SUSModder.Tests.Support.ItemLabels.Initialize(new LocalizationService(), "pl");
    }

    /// <summary>Przywraca domyślne polskie etykiety po teście (tak jak inne testy lokalizacji wiersza).</summary>
    public void Dispose() => SUSModder.Tests.Support.ItemLabels.Initialize(new LocalizationService(), "pl");

    private static ModInstanceItem Pack(int dllCount = 2, bool tou = false, string updated = "2026-09-29T10:00:00Z") =>
        new(new ModInstance
        {
            DisplayName = "Vanilla + ToU",
            BaseModName = "ToU",
            FullModVersion = "7.3.0",
            UpdatedAt = updated
        }, "tou.png", dllCount, tou);

    [Fact]
    public void SavedBadgeIsDefault() => Assert.Equal("Zapisany", Pack().PackStatusBadge);

    [Fact]
    public void UpdateStateShowsUpdateBadge()
    {
        var pack = Pack();
        pack.HasUpdateAvailable = true;
        Assert.Equal("Dostępna aktualizacja", pack.PackStatusBadge);
    }

    [Fact]
    public void ContentsCountShowsSingleModAndDlls() =>
        Assert.Equal("1 mod · 2 DLL", Pack().PackContentsCount);

    [Fact]
    public void RowSubtitleCombinesCountsAndBaseMod() =>
        Assert.Equal("1 mod · 2 DLL · ToU · v7.3.0", Pack().PackRowSubtitle);

    [Fact]
    public void ContentsItemCountIncludesTouConfig()
    {
        Assert.Equal(2, Pack().PackContentsItemCount);
        Assert.Equal(3, Pack(tou: true).PackContentsItemCount);
    }

    [Fact]
    public void LastUpdatedTextFormatsDate() =>
        Assert.Equal("29.09.2026", Pack().LastUpdatedText);

    [Fact]
    public void LastUpdatedTextFallsBackForInvalidDate() =>
        Assert.Equal("—", Pack(updated: "").LastUpdatedText);

    private static ModConfiguration Catalog(string stableAmong = "2026-8-18") => new()
    {
        Id = 12,
        ModType = "full",
        ModVersion = "1.7.9",
        AmongVersion = "2026-9-29",
        LatestStableVersion = "1.7.3",
        LatestBetaVersion = "1.7.9",
        AvailableReleases = new List<ModRelease>
        {
            new() { Version = "1.7.3", AmongVersion = stableAmong },
            new() { Version = "1.7.9", AmongVersion = "2026-9-29", IsBeta = true }
        }
    };

    private static ModInstanceItem CatalogPack(
        string version = "1.7.3",
        string among = "2026-8-18",
        string? pinned = null,
        bool autoUpdate = false,
        string requiredAmong = "2026-8-18") =>
        new(new ModInstance
        {
            DisplayName = "Escobarlandia",
            BaseModName = "Mira",
            BaseModId = 12,
            FullModVersion = version,
            AmongVersion = among,
            PinnedVersion = pinned,
            AutoUpdateEnabled = autoUpdate
        }, "mira.png", 2, false, Catalog(requiredAmong));

    [Fact]
    public void MatchingKnownReleaseCanBeReady()
    {
        var pack = CatalogPack();
        Assert.True(pack.PackCompatIsReady);
        Assert.Equal("2026-8-18", pack.DisplayAmongVersion);
        Assert.Equal("2026-8-18", pack.InstalledAmongVersion);
        Assert.Equal("2026-8-18", pack.RequiredAmongVersion);
        Assert.False(pack.HasGameVersionMismatch);
        Assert.False(pack.PackCompatHasMismatch);
        Assert.False(pack.ShowPackCompatNotChecked);
    }

    [Fact]
    public void SavedBetaGameVersionDoesNotMakeStablePackReady()
    {
        var pack = CatalogPack(among: "2026-9-29");
        Assert.False(pack.PackCompatIsReady);
        Assert.True(pack.PackCompatHasMismatch);
        Assert.True(pack.HasGameVersionMismatch);
        Assert.Equal("2026-9-29", pack.InstalledAmongVersion);
        Assert.Equal("2026-8-18", pack.RequiredAmongVersion);
        Assert.Null(pack.DisplayAmongVersion);
        Assert.False(pack.ShowGameVersionDetails);
        Assert.True(pack.ShowInstalledGameVersionDetails);
        Assert.True(pack.ShowRequiredGameVersionDetails);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("Nieznana")]
    [InlineData("latest")]
    [InlineData("not-a-version")]
    [InlineData("2026.13.40")]
    [InlineData("2026.2.31")]
    [InlineData("0000.1.1")]
    public void MatchingUnknownOrInvalidValuesNeverCountAsCompatible(string version)
    {
        var pack = CatalogPack(among: version, requiredAmong: version);

        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.PackCompatHasMismatch);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.Null(pack.InstalledAmongVersion);
        Assert.Null(pack.RequiredAmongVersion);
        Assert.Null(pack.DisplayAmongVersion);
        Assert.False(pack.HasGameVersionMismatch);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("Nieznana")]
    [InlineData("latest")]
    [InlineData("not-a-version")]
    [InlineData("2026.13.40")]
    [InlineData("2026.2.31")]
    [InlineData("0000.1.1")]
    public void InvalidRequiredGameVersionIsNotCheckedRatherThanMismatch(string version)
    {
        var pack = CatalogPack(requiredAmong: version);

        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.PackCompatHasMismatch);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.Equal("2026-8-18", pack.InstalledAmongVersion);
        Assert.Null(pack.RequiredAmongVersion);
        Assert.Null(pack.DisplayAmongVersion);
        Assert.False(pack.HasGameVersionMismatch);
    }

    [Fact]
    public void EquivalentGameVersionFormattingCanBeReady()
    {
        var pack = CatalogPack(among: "2026.08.18");

        Assert.True(pack.PackCompatIsReady);
        Assert.Equal("2026-8-18", pack.DisplayAmongVersion);
        Assert.Equal("2026.08.18", pack.InstalledAmongVersion);
        Assert.False(pack.PackCompatHasMismatch);
    }

    [Fact]
    public void MissingGameVersionIsNotCheckedRatherThanMismatch()
    {
        var pack = CatalogPack(among: "");
        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.PackCompatHasMismatch);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.Null(pack.InstalledAmongVersion);
        Assert.Equal("2026-8-18", pack.RequiredAmongVersion);
        Assert.Null(pack.DisplayAmongVersion);
        Assert.False(pack.HasGameVersionMismatch);
    }

    [Fact]
    public void ManifestUpdateUsesUpdateStatusInsteadOfNotChecked()
    {
        var pack = CatalogPack();
        pack.PackUpdateInfo = new ModPackUpdateInfo { HasUpdate = true };
        Assert.True(pack.ShowStatusUpdate);
        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.ShowPackCompatNotChecked);
    }

    [Fact]
    public void UnknownReleaseIsNotPresentedAsCompatible()
    {
        var pack = CatalogPack(version: "9.9.9", among: "2026-9-29");
        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.PackCompatHasMismatch);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.Equal("2026-9-29", pack.InstalledAmongVersion);
        Assert.Null(pack.RequiredAmongVersion);
        Assert.Null(pack.DisplayAmongVersion);
        Assert.False(pack.HasGameVersionMismatch);
    }

    [Fact]
    public void SameStableAndBetaNumberIsNotGuessedForPackCompatibility()
    {
        var catalog = Catalog();
        catalog.AvailableReleases =
        [
            new() { Version = "1.7.3", AmongVersion = "2026-8-18" },
            new() { Version = "1.7.3", AmongVersion = "2026-9-29", IsBeta = true }
        ];
        var pack = new ModInstanceItem(new ModInstance
        {
            FullModVersion = "1.7.3",
            AmongVersion = "2026-8-18"
        }, "mira.png", 2, false, catalog);

        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.PackCompatHasMismatch);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.Equal("2026-8-18", pack.InstalledAmongVersion);
        Assert.Null(pack.RequiredAmongVersion);
        Assert.False(pack.ShowBetaBadge);
    }

    [Fact]
    public void PinnedStableUsesPinnedVersionInsteadOfCurrentBeta()
    {
        var pack = CatalogPack(pinned: "1.7.3");
        Assert.True(pack.ShowPinnedVersionInfo);
        Assert.Equal("1.7.3", pack.DisplayVersion);
        Assert.Equal("2026-8-18", pack.DisplayAmongVersion);
        Assert.True(pack.PackCompatIsReady);
    }

    [Fact]
    public void ConflictingPinnedVersionIsHiddenAndNotChecked()
    {
        var pack = CatalogPack(version: "1.7.9", among: "2026-9-29", pinned: "1.7.3");
        Assert.Null(pack.DisplayVersion);
        Assert.False(pack.HasDisplayVersion);
        Assert.False(pack.PackCompatIsReady);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.Equal("Mira", pack.Subtitle);
    }

    [Fact]
    public void BusyAndUpdateStatesNeverClaimCompatibility()
    {
        var pack = CatalogPack();
        pack.IsBusy = true;
        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.ShowPackCompatNotChecked);

        pack.IsBusy = false;
        pack.HasUpdateAvailable = true;
        Assert.False(pack.PackCompatIsReady);
        Assert.False(pack.ShowPackCompatNotChecked);
    }

    [Fact]
    public void BadInstalledGameVersionStaysVisibleDuringBusyAndUpdateStates()
    {
        var pack = CatalogPack(among: "2026-9-29");

        pack.IsBusy = true;
        Assert.True(pack.HasGameVersionMismatch);
        Assert.True(pack.ShowInstalledGameVersionDetails);
        Assert.True(pack.ShowRequiredGameVersionDetails);
        Assert.False(pack.PackCompatHasMismatch);

        pack.IsBusy = false;
        pack.HasUpdateAvailable = true;
        Assert.True(pack.HasGameVersionMismatch);
        Assert.True(pack.ShowInstalledGameVersionDetails);
        Assert.True(pack.ShowRequiredGameVersionDetails);
        Assert.False(pack.PackCompatHasMismatch);
    }

    [Fact]
    public void FailedPackCheckNeverClaimsCompatibility()
    {
        var pack = CatalogPack();
        pack.PackUpdateInfo = new ModPackUpdateInfo { CheckSucceeded = false };
        Assert.False(pack.PackCompatIsReady);
        Assert.True(pack.ShowPackCompatNotChecked);
        Assert.True(pack.ShowPackCompatCheckFailed);
        Assert.False(pack.ShowPackCompatUnknown);
    }

    [Fact]
    public void UncheckedPackIsNotReportedAsFailedCheck()
    {
        var pack = CatalogPack(pinned: "1.7.3");
        Assert.False(pack.PackCompatCheckFailed);
        Assert.True(pack.PackCompatIsReady);
        Assert.False(pack.ShowPackCompatCheckFailed);
        Assert.False(pack.ShowPackCompatUnknown);
    }

    [Fact]
    public void FailedCheckIsDistinguishedFromNotChecked()
    {
        var pack = CatalogPack();
        Assert.False(pack.PackCompatCheckFailed);

        var notifications = new List<string?>();
        pack.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        pack.PackUpdateInfo = new ModPackUpdateInfo { CheckSucceeded = false };

        Assert.True(pack.PackCompatCheckFailed);
        Assert.True(pack.ShowPackCompatCheckFailed);
        Assert.False(pack.ShowPackCompatUnknown);
        Assert.Contains(nameof(ModInstanceItem.ShowPackCompatCheckFailed), notifications);
        Assert.Contains(nameof(ModInstanceItem.ShowPackCompatUnknown), notifications);
    }

    [Fact]
    public void DllRowBadgeStaysDllEvenWithBeta()
    {
        var dll = ModItemAdapter.FromConfig(new ModConfiguration { ModType = "dll", ModVersion = "1.2.3" });
        dll.IsInstalledBeta = true;
        Assert.Equal("DLL", dll.CatalogTypeBadge);
    }
}

/// <summary>E4: nowe klucze i18n istnieją w PL i EN z identycznymi placeholderami.</summary>
public class PackDllRedesignLocalizationTests
{
    private static readonly string[] NewKeys =
    [
        "UI.Packs.SavedBadge",
        "UI.Packs.ContentsCountFormat",
        "UI.Packs.LaunchPack",
        "UI.Packs.ContentsRow",
        "UI.DllManager.AddToPack",
        "UI.DllManager.CompatibleMods",
        "UI.Browser.NoDllsTitle",
        "UI.Browser.NoDllsHint",
        "UI.Inspector.CompatErrorTargets",
        "UI.Inspector.CompatWarningTargets",
        "UI.Inspector.CompatCheckFailed",
        "UI.Inspector.CompatPartial"
    ];

    [Fact]
    public void NewKeysExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl");
        var en = Read("en");
        foreach (var key in NewKeys)
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish), key);
            Assert.False(string.IsNullOrWhiteSpace(english), key);
            Assert.Equal(Placeholders(polish!), Placeholders(english!));
        }
    }

    private static string[] Placeholders(string value) =>
        Regex.Matches(value, @"\{([A-Za-z0-9_]+)(?:[},:])")
            .Select(match => match.Groups[1].Value).Distinct().Order().ToArray();

    private static Dictionary<string, string> Read(string locale)
    {
        var assembly = typeof(LocalizationService).Assembly;
        using var stream = assembly.GetManifestResourceStream($"SUSModder.Localization.{locale}.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var result = new Dictionary<string, string>();
        Flatten(document.RootElement, string.Empty, result);
        return result;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> result)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
            if (property.Value.ValueKind == JsonValueKind.Object)
                Flatten(property.Value, key, result);
            else if (property.Value.ValueKind == JsonValueKind.String)
                result[key] = property.Value.GetString()!;
        }
    }
}
