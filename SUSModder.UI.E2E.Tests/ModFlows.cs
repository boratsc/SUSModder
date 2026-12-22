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
        // Mod z dostępną betą ma w wierszu "Instaluj stabilną" zamiast "Instaluj".
        Row(session, main, modName).FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton").Or(cf.ByAutomationId("RowInstallStableButton")))!.AsButton().Invoke();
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

    /// <summary>
    /// "Moje zestawy" -> "Wklej kod" -> podgląd -> "Zainstaluj" -> komunikat o sukcesie; zwraca mapę instalacji zestawu.
    /// Zestaw z własnym DLL czeka na skan VirusTotal po stronie serwera: wtedy "Zainstaluj" jest zablokowane, ponawiamy.
    /// </summary>
    public static string InstallPackByCode(AppSession session, AutomationElement main, string code, string packName)
    {
        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        var deadline = DateTime.UtcNow.AddMinutes(15);
        while (true)
        {
            var enter = session.FindAllAny("HintEnterPackCodeButton").FirstOrDefault() ?? session.WaitForAny("HintEnterPackCodeButton");
            enter.AsButton().Invoke();
            session.WaitForAny("PackCodeBox").AsTextBox().Text = code;
            session.WaitForAny("PackCodeOkButton").AsButton().Invoke();
            var install = session.WaitForAny("PackPreviewInstallButton", TimeSpan.FromSeconds(90));
            // Własny DLL spoza katalogu: "Zainstaluj" odblokowuje dopiero zgoda na ryzyko.
            var consent = session.FindAllAny("PackPreviewRiskConsent").FirstOrDefault(c => !c.IsOffscreen);
            consent?.AsCheckBox().Toggle();   // każdy podgląd jest świeży, więc pole jest odznaczone (IsChecked w UIA bywa null)
            if (Retry.WhileFalse(() => install.IsEnabled, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(250), ignoreException: true).Result) { install.AsButton().Invoke(); break; }
            session.Artifact("uia-pack-not-installable.txt", session.DumpAll());
            Assert.True(DateTime.UtcNow < deadline, $"pack {code} still not installable after 15 min (server scan?)");
            session.WaitForAny("PackPreviewCancelButton").AsButton().Invoke();
            Thread.Sleep(TimeSpan.FromSeconds(30));
        }

        var map = Retry.WhileNull(() => FindPackMap(session.ModsRoot, packName), TimeSpan.FromMinutes(20), TimeSpan.FromSeconds(2)).Result;
        // "Zestaw zainstalowany pomyślnie!" w dialogu okna głównego; lista odświeża się po jego zamknięciu.
        session.WaitForAny("InlineDialogPrimaryButton", TimeSpan.FromMinutes(3)).AsButton().Invoke();
        session.Artifact("uia-after-pack-install.txt", session.DumpAll());
        Assert.True(map != null, $"no installation map of '{packName}' under {session.ModsRoot}");
        return map!;
    }

    /// <summary>Mapa instalacji (.susmodder-install.json) instancji zestawu o danej nazwie, Steam albo Epic.</summary>
    public static string? FindPackMap(string modsRoot, string packName) =>
        Directory.Exists(modsRoot)
            ? Directory.EnumerateFiles(modsRoot, ".susmodder-install.json", SearchOption.AllDirectories)
                .FirstOrDefault(f => File.ReadAllText(f).Contains(packName, StringComparison.Ordinal))
            : null;

    /// <summary>
    /// Scenariusze negatywne: czeka na informację o błędzie dla użytkownika (panel porażki, dialog, toast) i zwraca jej opis.
    /// Panel sukcesu instalacji w tym czasie to fałszywy sukces, czyli błąd aplikacji, a brak jakiejkolwiek informacji to cichy błąd.
    /// </summary>
    public static string ExpectErrorFeedback(AppSession session, AutomationElement main, TimeSpan timeout, string artifact)
    {
        var found = Retry.WhileNull(() =>
            {
                if (main.FindFirstDescendant(cf => cf.ByClassName("PostInstallSuccessView")) != null) return "FALSE SUCCESS: install success panel";
                if (main.FindFirstDescendant(cf => cf.ByClassName("PostInstallFailureView")) != null) return "failure panel";
                if (session.FindAllAny("PackPreviewBlockedText").FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Name)) is { } blocked)
                    return $"pack preview blocked: {blocked.Name}";
                if (session.FindAllAny("InlineDialogPrimaryButton").Length > 0) return "inline dialog";
                if (session.FindAllAny("OkButton").Length > 0) return "message dialog";
                return main.FindFirstDescendant(cf => cf.ByClassName("ToastNotificationView")) != null ? "toast" : null;
            }, timeout, TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact(artifact, $"feedback: {found ?? "NONE"}\n\n{session.DumpAll()}");
        Assert.True(found != null, $"no error feedback for the user within {timeout} (see {artifact})");
        Assert.False(found!.StartsWith("FALSE SUCCESS"), $"{found} (see {artifact})");
        return found;
    }

    /// <summary>
    /// open() ma otworzyć Eksplorator: czeka na nowe okno CabinetWClass z nazwą katalogu w tytule i zamyka nowe okna.
    /// </summary>
    public static void ExpectExplorerOpens(AppSession session, string folderName, Action open)
    {
        var desktop = session.Automation.GetDesktop();
        AutomationElement[] Explorers() => desktop.FindAllChildren(cf => cf.ByClassName("CabinetWClass"));
        var before = Explorers().Select(w => w.Properties.NativeWindowHandle.ValueOrDefault).ToHashSet();
        open();

        AutomationElement[] opened = [];
        try
        {
            var found = Retry.WhileFalse(() =>
            {
                opened = Explorers().Where(w => !before.Contains(w.Properties.NativeWindowHandle.ValueOrDefault)).ToArray();
                return opened.Any(w => w.Name.Contains(folderName, StringComparison.OrdinalIgnoreCase));
            }, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
            Assert.True(found, $"no Explorer window for '{folderName}'; new windows: {string.Join(", ", opened.Select(w => w.Name))}");
        }
        finally
        {
            foreach (var w in opened) AppSession.CloseWindowOf(w);
        }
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
