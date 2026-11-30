using System.Text.Json;
using System.Text.Json.Nodes;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

public class ModPackInstallerCustomFullAmongVersionTests
{
    [Fact]
    public void TryBuildCustomFullModConfig_UsesAmongVersionFromArtifact()
    {
        var pack = new ModPack { PackCode = "TEST-CODE-1234" };
        var artifact = new ModPackCustomArtifact
        {
            DisplayName = "Custom ToU",
            FileName = "overlay.zip",
            Version = "1.0.0",
            AmongVersion = "2024.6.18",
            DownloadUrl = "https://cdn.example/overlay.zip",
            SourceKind = "github_full",
            ModType = "full",
            Status = "clean"
        };

        var ok = ModPackInstaller.TryBuildCustomFullModConfig(pack, artifact, out var config, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.NotNull(config);
        Assert.Equal("2024-6-18", config!.AmongVersion);
        Assert.Equal("Custom ToU", config.ModName);
        Assert.Equal("https://cdn.example/overlay.zip", config.GitHubRepoOrLink);
    }

    [Fact]
    public void TryBuildCustomFullModConfig_FallsBackToPackMetadata()
    {
        var pack = new ModPack
        {
            PackCode = "TEST-CODE-1234",
            Metadata = JsonSerializer.SerializeToElement(new { amongVersion = "2025-3-25" })
        };
        var artifact = new ModPackCustomArtifact
        {
            DisplayName = "Custom",
            FileName = "overlay.zip",
            DownloadUrl = "https://cdn.example/overlay.zip",
            SourceKind = "github_full",
            ModType = "full"
        };

        var ok = ModPackInstaller.TryBuildCustomFullModConfig(pack, artifact, out var config, out var error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal("2025-3-25", config!.AmongVersion);
    }

    [Fact]
    public void TryBuildCustomFullModConfig_MissingAmongVersion_Fails()
    {
        var pack = new ModPack { PackCode = "TEST-CODE-1234" };
        var artifact = new ModPackCustomArtifact
        {
            DisplayName = "Custom",
            FileName = "overlay.zip",
            DownloadUrl = "https://cdn.example/overlay.zip",
            SourceKind = "github_full",
            ModType = "full"
        };

        var ok = ModPackInstaller.TryBuildCustomFullModConfig(pack, artifact, out var config, out var error);

        Assert.False(ok);
        Assert.Null(config);
        Assert.Equal("custom_full_among_version_missing", error);
    }

    [Fact]
    public void TryReadAmongVersionFromMetadata_ReadsCamelAndSnakeCase()
    {
        Assert.True(ModPackService.TryReadAmongVersionFromMetadata(
            JsonSerializer.SerializeToElement(new { among_version = "2024-8-4" }),
            out var snake));
        Assert.Equal("2024-8-4", snake);

        Assert.True(ModPackService.TryReadAmongVersionFromMetadata(
            JsonSerializer.SerializeToElement(new { amongVersion = "2024-8-4" }),
            out var camel));
        Assert.Equal("2024-8-4", camel);
    }

    /// <summary>
    /// Prawdziwie sparsowana paczka API (nie złożony ręcznie obiekt): parse uzupełnia artefakt wersją gry z metadata
    /// (podgląd/instalacja ją pokazują), a naprawa nadal czyta surowe metadata i odrzuca odstającą spację.
    /// </summary>
    [Fact]
    public void StrictRaw_ApiParsedMetadataPlainExactValue_Succeeds()
    {
        var pack = ParseApiPack("2026-8-18");

        Assert.NotNull(pack.CustomFullMod);
        Assert.Equal("2026-8-18", pack.CustomFullMod!.AmongVersion);
        Assert.True(ModPackInstaller.TryBuildCustomFullModConfigStrictRaw(
            pack, pack.CustomFullMod, out var config, out var error));
        Assert.Null(error);
        Assert.Equal("2026-8-18", config!.AmongVersion);
    }

    [Theory]
    [InlineData(" 2026-8-18")]
    [InlineData("2026-8-18 ")]
    public void StrictRaw_ApiParsedMetadataWhitespace_Fails(string metadataAmongVersion)
    {
        var pack = ParseApiPack(metadataAmongVersion);

        // Kopia tylko dla podglądu/instalacji jest przycięta; naprawa i tak czyta surowe Metadata i odrzuca spację.
        Assert.Equal("2026-8-18", pack.CustomFullMod!.AmongVersion);
        Assert.False(ModPackInstaller.TryBuildCustomFullModConfigStrictRaw(
            pack, pack.CustomFullMod, out var config, out _));
        Assert.Null(config);
    }

    [Fact]
    public void StrictRaw_ApiParsedArtifactWhitespace_DoesNotFallBackToValidMetadata()
    {
        // Artefakt ma odstającą spację, metadata poprawną datę: metadata nie może ukryć wadliwego źródła.
        var pack = ParseApiPack("2026-8-18", artifactAmongVersion: " 2026-8-18");

        Assert.Equal(" 2026-8-18", pack.CustomFullMod!.AmongVersion);
        Assert.False(ModPackInstaller.TryBuildCustomFullModConfigStrictRaw(
            pack, pack.CustomFullMod, out var config, out _));
        Assert.Null(config);
    }

    private static ModPack ParseApiPack(string metadataAmongVersion, string? artifactAmongVersion = null)
    {
        var artifact = new JsonObject
        {
            ["artifactId"] = "full-1",
            ["sourceKind"] = "uploaded_full",
            ["modType"] = "full",
            ["fileName"] = "overlay.zip",
            ["displayName"] = "Custom ToU",
            ["version"] = "1.7.3",
            ["downloadUrl"] = "https://cdn.example/overlay.zip",
            ["status"] = "clean"
        };
        if (artifactAmongVersion != null)
            artifact["amongVersion"] = artifactAmongVersion;

        var root = new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["pack"] = new JsonObject
                {
                    ["packCode"] = "TEST-CODE-1234",
                    ["customArtifacts"] = new JsonArray(artifact),
                    ["metadata"] = new JsonObject { ["amongVersion"] = metadataAmongVersion }
                }
            }
        };

        var pack = ModPackService.ParsePackFromJsonForTests(root.ToJsonString());
        Assert.NotNull(pack);
        return pack!;
    }
}
