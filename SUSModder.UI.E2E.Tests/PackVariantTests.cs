namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Warianty zestawów (PackFixtures: bieżący mod, starsza wersja, DLL z katalogu, DLL z GitHuba) instalowane z kodu
/// w trybie Steam i Epic. Epic używa prawdziwej sesji legendary konta na vm201 (decyzja 2026-12-18).
/// Sprawdzenie na mapie instalacji instancji: mod, wersja i wpisy DLL.
/// </summary>
[Trait("Area", "Modpacks")]
public class PackVariantTests
{
    public static TheoryData<PackVariant, string> Cases()
    {
        var data = new TheoryData<PackVariant, string>();
        foreach (var variant in Enum.GetValues<PackVariant>())
            foreach (var platform in new[] { "steam", "epic" })
                data.Add(variant, platform);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void InstallPackVariant_FromCode(PackVariant variant, string platform)
    {
        var spec = PackFixtures.Specs[variant];
        var code = PackFixtures.Code(variant);
        var epic = platform == "epic";
        using var session = new AppSession($"pack-{variant}-{platform}", realEpicSession: epic);
        var main = session.CompleteFirstRun(platformId: epic ? "PlatformEpic" : "PlatformSteam");
        Assert.EndsWith(platform, main.Title, StringComparison.OrdinalIgnoreCase);

        var map = ModFlows.InstallPackByCode(session, main, code, spec.Name);
        var mapText = File.ReadAllText(map);
        session.Artifact("installation-map.json", mapText);
        foreach (var expected in spec.Expect)
            Assert.True(mapText.Contains(expected, StringComparison.OrdinalIgnoreCase), $"{spec.Name} ({platform}): '{expected}' missing in {map}");
        Assert.True(Directory.Exists(Path.Combine(Path.GetDirectoryName(map)!, "BepInEx")), $"no BepInEx next to {map}");
    }
}
