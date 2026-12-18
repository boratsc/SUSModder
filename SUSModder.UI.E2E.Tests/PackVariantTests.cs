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
        session.Artifact("installation-map.txt", mapText); // runner kopiuje tylko *.txt i *.log
        // Steam: BepInEx obok mapy; Epic ma inny układ instancji, więc szukamy wtyczek w całym izolowanym katalogu danych.
        var bepInEx = Directory.EnumerateDirectories(session.DataRoot, "BepInEx", SearchOption.AllDirectories)
            .Where(d => Directory.Exists(Path.Combine(d, "plugins")) && Directory.EnumerateFiles(Path.Combine(d, "plugins"), "*.dll", SearchOption.AllDirectories).Any())
            .ToList();
        var pluginFiles = bepInEx.SelectMany(d => Directory.EnumerateFiles(Path.Combine(d, "plugins"), "*.dll", SearchOption.AllDirectories))
            .Select(Path.GetFileName).ToList();
        session.Artifact("instance-files.txt", string.Join("\n",
            Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(map)!, "*", SearchOption.AllDirectories).Take(300)) + "\n\nBepInEx: " + string.Join("\n", bepInEx));
        Assert.True(bepInEx.Count > 0, $"{spec.Name} ({platform}): no BepInEx with plugins (see instance-files.txt)");
        // Mapa instalacji zna tylko DLL z katalogu; własny DLL zestawu (GitHub) sprawdzamy po pliku w plugins.
        foreach (var expected in spec.Expect)
            Assert.True(mapText.Contains(expected, StringComparison.OrdinalIgnoreCase) || pluginFiles.Any(f => f!.Contains(expected, StringComparison.OrdinalIgnoreCase)),
                $"{spec.Name} ({platform}): '{expected}' neither in {map} nor in plugins (see instance-files.txt)");
    }
}
