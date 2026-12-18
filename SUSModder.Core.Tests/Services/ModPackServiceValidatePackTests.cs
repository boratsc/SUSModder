using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72: bramka <see cref="ModPackService.ValidatePack"/> przed instalacją zestawu. Błąd tutaj wpuszcza do gry
/// niezeskanowane lub zablokowane DLL, więc każdy kod odmowy ma własny test. Czysta logika, bez sieci i dysku;
/// katalog moda głównego podstawiamy przez <see cref="ConfigManager.SetRepository"/> (atrapa).
/// </summary>
[Collection("Mod pack installation")]
public sealed class ModPackServiceValidatePackTests : IDisposable
{
    private const int CatalogModId = 10;

    private readonly ModPackService _service;

    public ModPackServiceValidatePackTests()
    {
        var repo = new Mock<IModRepository>();
        repo.Setup(r => r.GetAllMods()).Returns(
            [new ModConfiguration { Id = CatalogModId, ModName = "Town of Us", ModType = "full" }]);
        ConfigManager.SetRepository(repo.Object);

        var hardware = new Mock<IHardwareIdProvider>();
        hardware.Setup(x => x.GetAnonymousUserHash()).Returns(new string('c', 64));
        _service = new ModPackService(
            new ConfigurationBuilder().Build(),
            new Mock<IDiagnosticsOutput>().Object,
            hardware.Object,
            new Mock<ISUSModderApiClient>().Object,
            Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"), "pack-owner-tokens"));
    }

    public void Dispose()
    {
        // Atrapa katalogu nie może przeciekać do kolejnych klas (globalny stan statyczny).
        var empty = new Mock<IModRepository>();
        empty.Setup(r => r.GetAllMods()).Returns([]);
        ConfigManager.SetRepository(empty.Object);
    }

    private static ModPack CatalogPack() => new()
    {
        PackCode = "ABCD-EFGH-JKLM",
        FullMod = new ModPackFullMod { Id = CatalogModId, Version = "5.5.0" },
        Status = "ready"
    };

    private static ModPackExternalDll ExternalDll(string vtStatus) =>
        new() { FileName = "ext.dll", Sha256 = new string('a', 64), VtStatus = vtStatus };

    private static ModPackCustomArtifact Artifact(string status, string kind = "uploaded_dll") =>
        new() { ArtifactId = "a1", SourceKind = kind, FileName = "c.dll", Status = status };

    private static ModPackCustomArtifact CustomFull(string status) =>
        new() { ArtifactId = "f1", SourceKind = "github_full", ModType = "full", FileName = "m.zip", Status = status };

    // --- mod główny ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoFullMod_IsInvalidFullMod(bool zeroId)
    {
        var pack = new ModPack { FullMod = zeroId ? new ModPackFullMod { Id = 0 } : null };

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("INVALID_FULL_MOD", result.ErrorCode);
    }

    [Fact]
    public void FullModMissingFromCatalog_IsRejected()
    {
        var pack = CatalogPack();
        pack.FullMod = new ModPackFullMod { Id = 999 };

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("MOD_NOT_IN_CATALOG", result.ErrorCode);
    }

    [Fact]
    public void CleanCatalogPackWithoutCustomContent_IsValidAndNeedsNoConsent()
    {
        var result = _service.ValidatePack(CatalogPack(), externalDllConsentGiven: false);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorCode);
        Assert.False(result.RequiresExternalDllConsent);
        Assert.False(result.BlocksExternalDllInstall);
    }

    // --- CUSTOM_CONTENT_PENDING_SCAN ---

    [Theory]
    [InlineData("scanning")]
    [InlineData("SCANNING")]
    public void PackStillScanning_IsPendingScan(string status)
    {
        var pack = CatalogPack();
        pack.Status = status;

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
        // Bez treści własnej nie ma czego blokować po stronie DLL.
        Assert.False(result.RequiresExternalDllConsent);
        Assert.False(result.BlocksExternalDllInstall);
    }

    [Fact]
    public void NotInstallableWithCustomContent_IsPendingScanAndBlocksExternalDlls()
    {
        var pack = CatalogPack();
        pack.Installable = false;
        pack.ExternalDlls = [ExternalDll("clean")];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
        Assert.True(result.RequiresExternalDllConsent);
        Assert.True(result.BlocksExternalDllInstall);
    }

    [Fact]
    public void NotInstallableWithoutCustomContent_IsPendingScanWithoutBlockFlags()
    {
        var pack = CatalogPack();
        pack.Installable = false;

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
        Assert.False(result.BlocksExternalDllInstall);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("Draft")]
    public void CustomFullInDraft_IsPendingScan(string status)
    {
        var pack = new ModPack { Status = status, CustomFullMod = CustomFull("clean") };

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
        Assert.True(result.BlocksExternalDllInstall);
    }

    [Fact]
    public void CustomFullArtifactPending_IsPendingScan()
    {
        var pack = new ModPack { Status = "ready", CustomFullMod = CustomFull("pending") };

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
    }

    [Fact]
    public void DraftStatusOnCatalogPack_IsNotTreatedAsPending()
    {
        // Wersja robocza blokuje tylko zestawy z własnym modem głównym; zwykły zestaw z katalogu przechodzi.
        var pack = CatalogPack();
        pack.Status = "draft";

        Assert.True(_service.ValidatePack(pack, externalDllConsentGiven: false).IsValid);
    }

    // --- CUSTOM_CONTENT_REJECTED ---

    [Fact]
    public void BlockedPack_IsRejectedAndBlocksExternalDlls_EvenWithConsent()
    {
        var pack = CatalogPack();
        pack.Status = "blocked";

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("CUSTOM_CONTENT_REJECTED", result.ErrorCode);
        Assert.True(result.BlocksExternalDllInstall);
        Assert.False(result.RequiresExternalDllConsent);
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("suspicious")]
    [InlineData("pending")]
    public void NonCleanCustomArtifact_IsRejected(string artifactStatus)
    {
        var pack = CatalogPack();
        pack.CustomArtifacts = [Artifact(artifactStatus)];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("CUSTOM_CONTENT_REJECTED", result.ErrorCode);
        Assert.True(result.RequiresExternalDllConsent);
        Assert.True(result.BlocksExternalDllInstall);
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("suspicious")]
    public void ScanningPackWithRejectedOrSuspiciousArtifact_IsRejectedNotPending(string artifactStatus)
    {
        var pack = CatalogPack();
        pack.Status = "scanning";
        pack.CustomArtifacts = [Artifact(artifactStatus)];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_REJECTED", result.ErrorCode);
    }

    [Fact]
    public void ScanningPackWithPendingArtifact_StaysPendingScan()
    {
        var pack = CatalogPack();
        pack.Status = "scanning";
        pack.CustomArtifacts = [Artifact("pending")];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
    }

    [Fact]
    public void ScanningPackWithRejectedExternalDll_IsRejectedNotPending()
    {
        var pack = CatalogPack();
        pack.Status = "scanning";
        pack.ExternalDlls = [ExternalDll("rejected")];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_REJECTED", result.ErrorCode);
    }

    [Fact]
    public void BlockedStatusWinsOverNotInstallable()
    {
        var pack = CatalogPack();
        pack.Status = "blocked";
        pack.Installable = false;
        pack.ExternalDlls = [ExternalDll("clean")];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.True(pack.IsBlockedOrNonCleanPack);
        Assert.Equal("CUSTOM_CONTENT_REJECTED", result.ErrorCode);
    }

    // --- zewnętrzne DLL: SUSPICIOUS / PENDING / CONSENT ---

    [Theory]
    [InlineData("suspicious")]
    [InlineData("Suspicious")]
    public void SuspiciousExternalDll_IsBlocked_EvenWithConsent(string vtStatus)
    {
        var pack = CatalogPack();
        pack.ExternalDlls = [ExternalDll(vtStatus)];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("CUSTOM_CONTENT_SUSPICIOUS", result.ErrorCode);
        Assert.True(result.RequiresExternalDllConsent);
        Assert.True(result.BlocksExternalDllInstall);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("scanning")]
    [InlineData("")]
    public void NotYetCleanExternalDll_IsPendingScan_EvenWithConsent(string vtStatus)
    {
        var pack = CatalogPack();
        pack.ExternalDlls = [ExternalDll(vtStatus)];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.False(result.IsValid);
        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
        Assert.True(result.BlocksExternalDllInstall);
    }

    [Fact]
    public void OneSuspiciousAmongCleanExternalDlls_BlocksWholePack()
    {
        var pack = CatalogPack();
        pack.ExternalDlls = [ExternalDll("clean"), ExternalDll("suspicious"), ExternalDll("clean")];

        Assert.Equal("CUSTOM_CONTENT_SUSPICIOUS", _service.ValidatePack(pack, true).ErrorCode);
    }

    [Fact]
    public void CleanExternalDllWithoutConsent_RequiresConsent_ButDoesNotBlock()
    {
        var pack = CatalogPack();
        pack.ExternalDlls = [ExternalDll("clean")];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: false);

        Assert.False(result.IsValid);
        Assert.Equal("CONSENT_REQUIRED", result.ErrorCode);
        Assert.True(result.RequiresExternalDllConsent);
        Assert.False(result.BlocksExternalDllInstall);
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("CLEAN")]
    public void CleanExternalDllWithConsent_IsValid(string vtStatus)
    {
        var pack = CatalogPack();
        pack.ExternalDlls = [ExternalDll(vtStatus)];

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorCode);
        Assert.True(result.RequiresExternalDllConsent);
        Assert.False(result.BlocksExternalDllInstall);
    }

    [Fact]
    public void CleanCustomArtifactWithoutConsent_RequiresConsent()
    {
        var pack = CatalogPack();
        pack.CustomArtifacts = [Artifact("clean")];

        Assert.Equal("CONSENT_REQUIRED", _service.ValidatePack(pack, false).ErrorCode);
        Assert.True(_service.ValidatePack(pack, true).IsValid);
    }

    // --- własny mod główny ---

    [Fact]
    public void CleanCustomFullMod_SkipsCatalogLookup_ButStillRequiresConsent()
    {
        // Brak FullMod w katalogu nie przeszkadza własnemu modowi głównemu, ale to nadal treść użytkownika.
        var pack = new ModPack { Status = "ready", CustomFullMod = CustomFull("clean") };

        var withoutConsent = _service.ValidatePack(pack, externalDllConsentGiven: false);
        var withConsent = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CONSENT_REQUIRED", withoutConsent.ErrorCode);
        Assert.True(withConsent.IsValid);
        Assert.True(withConsent.RequiresExternalDllConsent);
    }

    // --- SUS-94: komunikaty z kluczy lokalizacji i przyczyna odmowy zgodna z prawdą ---
    // Bez serwisu lokalizacji CoreText zwraca sam klucz, więc asercja na klucz dowodzi braku tekstu na sztywno.

    [Theory]
    [InlineData("malicious")]
    [InlineData("suspicious")]
    public void NotInstallableWithoutCustomContentAndFlaggedByScan_IsRejectedNotPending(string vtStatus)
    {
        var pack = CatalogPack();
        pack.Installable = false;
        pack.VtStatus = vtStatus;

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_REJECTED", result.ErrorCode);
        Assert.Equal("ModPacks.Errors.BlockedByScan", result.ErrorMessage);
    }

    [Fact]
    public void NotInstallableWithoutCustomContentAndNoVerdict_IsPendingScanWithOwnMessage()
    {
        var pack = CatalogPack();
        pack.Installable = false;

        var result = _service.ValidatePack(pack, externalDllConsentGiven: true);

        Assert.Equal("CUSTOM_CONTENT_PENDING_SCAN", result.ErrorCode);
        Assert.Equal("ModPacks.Errors.PendingScan", result.ErrorMessage);
    }

    [Fact]
    public void CustomContentMessagesComeFromLocalizationKeys()
    {
        var pending = CatalogPack();
        pending.Status = "scanning";
        pending.ExternalDlls = [ExternalDll("clean")];
        var rejected = CatalogPack();
        rejected.Status = "blocked";
        rejected.ExternalDlls = [ExternalDll("clean")];
        var nonClean = CatalogPack();
        nonClean.CustomArtifacts = [Artifact("rejected")];
        var dll = CatalogPack();
        dll.ExternalDlls = [ExternalDll("suspicious")];

        Assert.Equal("ModPacks.Errors.CustomContentPendingScan", _service.ValidatePack(pending, true).ErrorMessage);
        Assert.Equal("ModPacks.Errors.CustomContentNotClean", _service.ValidatePack(rejected, true).ErrorMessage);
        Assert.Equal("ModPacks.Errors.CustomContentNotClean", _service.ValidatePack(nonClean, true).ErrorMessage);
        Assert.Equal("ModPacks.Errors.ExternalDllNotClean", _service.ValidatePack(dll, true).ErrorMessage);
    }
}
