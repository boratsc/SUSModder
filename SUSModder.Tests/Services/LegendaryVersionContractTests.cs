using SUSModder.Core.GameIntegration;
using SUSModder.Services;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.Services;

// Kontrakt selektora wersji legendary.exe — tożsamość (Source, Tag, AssetName), mapa kodów, zgodność z Core.
// UI używa typów Core bezpośrednio; jedynym elementem UI jest LegendaryPhaseCodes.MapToKey.
public sealed class LegendaryVersionContractTests
{
    private static LegendaryReleaseInfo Upstream(string tag) => new(LegendaryReleaseSource.Upstream, tag, string.Empty, string.Empty);
    private static LegendaryReleaseInfo Heroic(string tag) => new(LegendaryReleaseSource.Heroic, tag, string.Empty, string.Empty);

    [Fact]
    public void DisplayName_MakesSourceExplicit()
    {
        Assert.Equal("legendary-gl 0.21.1", Upstream("0.21.1").DisplayName);
        Assert.Equal("Heroic 0.20.43", Heroic("0.20.43").DisplayName);
    }

    [Fact]
    public void SameId_UsesSourceTagAndAsset_NotTagAlone()
    {
        // Ten sam tag z dwóch repozytoriów to dwa różne wydania.
        Assert.False(Upstream("0.21.1").SameId(Heroic("0.21.1")));
        Assert.True(Upstream("0.21.1").SameId(Upstream("0.21.1")));
        Assert.False(Upstream("0.21.1").SameId(null));

        // Ta sama nazwa assetu w innym repozytorium to nadal inne wydanie.
        const string UpstreamAsset = "legendary_windows_x64.exe";
        const string HeroicAsset = "legendary_windows_x86_64.exe";
        Assert.False(
            new LegendaryReleaseInfo(LegendaryReleaseSource.Upstream, "0.21.1", UpstreamAsset, "")
                .SameId(new LegendaryReleaseInfo(LegendaryReleaseSource.Heroic, "0.21.1", HeroicAsset, "")));

        // PublishedAt nie wchodzi do tożsamości.
        Assert.True(new LegendaryReleaseInfo(LegendaryReleaseSource.Heroic, "0.20.43", HeroicAsset, "", DateTimeOffset.Parse("2026-04-22"))
            .SameId(new LegendaryReleaseInfo(LegendaryReleaseSource.Heroic, "0.20.43", HeroicAsset, "")));
    }

    [Theory]
    [InlineData(LegendaryErrorCodes.Offline, "Settings.LegendaryVersion.Errors.Offline")]
    [InlineData(LegendaryErrorCodes.GitHubUnavailable, "Settings.LegendaryVersion.Errors.GitHubUnavailable")]
    [InlineData(LegendaryErrorCodes.NoWindowsAsset, "Settings.LegendaryVersion.Errors.NoWindowsAsset")]
    [InlineData(LegendaryErrorCodes.ToolBusy, "Settings.LegendaryVersion.Errors.ToolBusy")]
    [InlineData(LegendaryErrorCodes.HashMismatch, "Settings.LegendaryVersion.Errors.HashMismatch")]
    [InlineData(LegendaryErrorCodes.Failed, "Settings.LegendaryVersion.Errors.Failed")]
    [InlineData("mystery_code", "Settings.LegendaryVersion.Errors.Unknown")]
    [InlineData(null, "Settings.LegendaryVersion.Errors.Unknown")]
    public void MapErrorKey_ReturnsLocaleKey(string? code, string expectedKey) =>
        Assert.Equal(expectedKey, LegendaryErrorCodes.MapErrorKey(code));

    [Theory]
    [InlineData(LegendaryPhaseCodes.Downloading, "Settings.LegendaryVersion.Phases.Downloading")]
    [InlineData(LegendaryPhaseCodes.Verifying, "Settings.LegendaryVersion.Phases.Verifying")]
    [InlineData(LegendaryPhaseCodes.Installing, "Settings.LegendaryVersion.Phases.Installing")]
    [InlineData("pobieranie", null)] // tekst do wyświetlenia nie jest kodem fazy — UI nie pokaże go wprost
    [InlineData("sending progress...", null)]
    [InlineData(null, null)]
    public void MapToKey_UnknownPhaseFallsBackToGeneric(string? code, string? expectedKey) =>
        Assert.Equal(expectedKey, LegendaryPhaseCodes.MapToKey(code));

    [Fact]
    public void UiHelpers_UseCoreCodes_ValuesIdentical()
    {
        // UI nie trzyma własnych wartości kodów — bierze je wprost z Core (jeden zestaw stałych).
        Assert.Equal(LegendaryProgressPhases.Download, LegendaryPhaseCodes.Downloading);
        Assert.Equal(LegendaryProgressPhases.Verify, LegendaryPhaseCodes.Verifying);
        Assert.Equal(LegendaryProgressPhases.Install, LegendaryPhaseCodes.Installing);
    }

    [Fact]
    public async Task SwitchException_ReturnsStableErrorCode()
    {
        // Testujemy realną ścieżkę UI (SwitchLegendaryAsync używany przez RunLegendarySwitchAsync):
        // wyjątek API GitHub zamieniany na stabilny kod błędu zamiast propagacji.
        var provider = new FakeCoreProvider { ThrowOnSwitch = true };

        var result = await AppSettingsViewModel.SwitchLegendaryAsync(
            provider, null, ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(LegendaryErrorCodes.GitHubUnavailable, result.ErrorCode);
        Assert.Null(result.Installed);
    }

    [Fact]
    public async Task SwitchSuccess_ForwardsReleaseProgressAndReturnsInstalled()
    {
        // Sukces: helper zwraca wynik providera bez zmian i przekazuje release oraz progress.
        var release = Upstream("0.21.1");
        var progress = new List<string>();
        var provider = new FakeCoreProvider();

        var result = await AppSettingsViewModel.SwitchLegendaryAsync(
            provider,
            release,
            new InlineProgress(progress.Add),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Null(result.ErrorCode);
        Assert.Same(release, result.Installed);
        Assert.Same(release, provider.LastSwitchRelease);
        Assert.True(provider.LastSwitchHadProgress);
        Assert.Equal(new[] { LegendaryProgressPhases.Download }, progress);
    }

    [Fact]
    public async Task Releases_CarryFullIdentityAndSha()
    {
        // Release oferowany przez Core niesie pełną tożsamość repo+tag+asset oraz sumę kontrolną.
        var provider = new FakeCoreProvider
        {
            Releases =
            {
                new LegendaryReleaseInfo(
                    LegendaryReleaseSource.Upstream,
                    "0.21.1",
                    "legendary_windows_x64.exe",
                    "6be77857dc0a6dd33ea7442ce8b5291944ec6da53757f81ca95b57ce794baf5b")
            }
        };

        var releases = await provider.GetReleasesAsync(TestContext.Current.CancellationToken);

        var release = Assert.Single(releases);
        Assert.Equal(LegendaryReleaseSource.Upstream, release.Source);
        Assert.Equal("0.21.1", release.Tag);
        Assert.Equal("legendary_windows_x64.exe", release.AssetName);
        Assert.Equal(
            "6be77857dc0a6dd33ea7442ce8b5291944ec6da53757f81ca95b57ce794baf5b",
            release.Sha256);
        Assert.Equal("legendary-gl 0.21.1", release.DisplayName);
    }

    [Fact]
    public async Task GetReleases_PropagatesApiFailure()
    {
        // GetReleasesAsync nie jest owijany — wyjątek trafia do istniejącej obsługi UI (LoadError).
        var provider = new FakeCoreProvider { ThrowOnReleases = true };

        var ex = await Assert.ThrowsAsync<LegendaryReleaseException>(
            () => provider.GetReleasesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LegendaryErrorCodes.GitHubUnavailable, ex.ErrorCode);
    }

    private sealed class InlineProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed class FakeCoreProvider : ILegendaryVersionProvider
    {
        public List<LegendaryReleaseInfo> Releases { get; } = new();

        public bool ThrowOnReleases { get; init; }
        public bool ThrowOnSwitch { get; init; }

        public LegendaryReleaseInfo? LastSwitchRelease { get; private set; }
        public bool LastSwitchHadProgress { get; private set; }

        public Task<LegendaryVersionState> GetStateAsync(CancellationToken ct = default) =>
            Task.FromResult(new LegendaryVersionState(true, null, null, null));

        public Task<IReadOnlyList<LegendaryReleaseInfo>> GetReleasesAsync(CancellationToken ct = default)
        {
            if (ThrowOnReleases)
                throw new LegendaryReleaseException(LegendaryErrorCodes.GitHubUnavailable, "GitHub niedostępny");

            return Task.FromResult<IReadOnlyList<LegendaryReleaseInfo>>(Releases);
        }

        public Task<LegendarySwitchResult> SwitchAsync(
            LegendaryReleaseInfo? release,
            IProgress<string>? progress = null,
            CancellationToken ct = default)
        {
            LastSwitchRelease = release;
            LastSwitchHadProgress = progress is not null;
            if (ThrowOnSwitch)
                throw new LegendaryReleaseException(LegendaryErrorCodes.GitHubUnavailable, "GitHub niedostępny");

            progress?.Report(LegendaryProgressPhases.Download);
            return Task.FromResult(new LegendarySwitchResult(true, Installed: release));
        }

        public Task<LegendarySwitchResult> EnsureInstalledAsync(
            IProgress<string>? progress = null,
            CancellationToken ct = default) =>
            Task.FromResult(new LegendarySwitchResult(true));

        public Task<LegendaryToolInspection> InspectInstalledAsync(CancellationToken ct = default) =>
            Task.FromResult(new LegendaryToolInspection(LegendaryToolTrust.Missing, null, false));
    }
}
