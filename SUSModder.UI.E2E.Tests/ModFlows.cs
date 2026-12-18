using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Wspólne kroki scenariuszy na katalogu modów.</summary>
public static class ModFlows
{
    /// <summary>Mod do scenariuszy instalacji: SUSMODDER_UI_E2E_MOD, domyślnie "Town of Us" (Steam, ma dodatki DLL).</summary>
    public static readonly string ModName = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_MOD") ?? "Town of Us";

    public static AutomationElement Row(AppSession session, AutomationElement main, string? modName = null) =>
        Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem).And(cf.ByName(modName ?? ModName))),
            TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500), ignoreException: true).Result
        ?? throw new TimeoutException($"catalog row '{modName ?? ModName}' not found\n{session.DumpAll()}");

    /// <summary>"Instaluj" w wierszu katalogu i czekanie na panel po instalacji; zwraca panel sukcesu (zostaje otwarty).</summary>
    public static AutomationElement InstallFromRow(AppSession session, AutomationElement main, string? modName = null)
    {
        Row(session, main, modName).FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton"))!.AsButton().Invoke();
        return ExpectInstallSuccess(session, main);
    }

    /// <summary>Panel po instalacji (sukces albo porażka), pobranie vanilli i moda z CDN: zwykle ok. minuty.</summary>
    public static AutomationElement WaitPostInstallPanel(AppSession session, AutomationElement main, string artifact = "uia-after-install.txt")
    {
        var result = Retry.WhileNull(() => main.FindFirstDescendant(cf =>
                    cf.ByClassName("PostInstallSuccessView").Or(cf.ByClassName("PostInstallFailureView"))),
            TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2), ignoreException: true).Result;
        session.Artifact(artifact, session.DumpAll());
        Assert.True(result != null, $"no post-install panel within 15 min (see {artifact})");
        return result!;
    }

    public static AutomationElement ExpectInstallSuccess(AppSession session, AutomationElement main, string artifact = "uia-after-install.txt")
    {
        var panel = WaitPostInstallPanel(session, main, artifact);
        Assert.True(panel.ClassName == "PostInstallSuccessView", $"install failed (see {artifact})");
        return panel;
    }

    /// <summary>Ustawienia z rozwiniętą sekcją "Zaawansowane" (tryb gry, reset fabryczny i in.).</summary>
    public static void OpenSettingsAdvanced(AppSession session, AutomationElement main)
    {
        session.WaitFor(main, "SettingsSidebarButton").AsButton().Invoke();
        session.WaitForAny("SettingsAdvancedExpander").FindFirstDescendant(cf => cf.ByAutomationId("ExpanderHeader"))!
            .AsToggleButton().Toggle();
    }

    /// <summary>Katalog instancji z Among Us.exe i BepInEx pod katalogiem modów (pomija czystą vanillę z cache).</summary>
    public static string? FindInstance(string modsRoot) =>
        Directory.Exists(modsRoot)
            ? Directory.EnumerateFiles(modsRoot, "Among Us.exe", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName)
                .FirstOrDefault(d => Directory.Exists(Path.Combine(d!, "BepInEx")))
            : null;

    /// <summary>Skrót zawartości BepInEx/plugins: zmienia się, gdy aktualizacja podmienia pliki moda.</summary>
    public static string PluginsFingerprint(string instanceDir) =>
        string.Join("\n", PluginFiles(instanceDir).Select(f =>
            $"{Path.GetRelativePath(instanceDir, f)} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))}"));

    public static string[] PluginFiles(string instanceDir) =>
        Directory.EnumerateFiles(Path.Combine(instanceDir, "BepInEx", "plugins"), "*.dll", SearchOption.AllDirectories)
            .Order().ToArray();
}
