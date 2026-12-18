using System.Collections.Concurrent;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

public enum PackVariant { Current, OlderVersion, CatalogDlls, GithubDll }

/// <summary>Zawartość wariantu zestawu testowego (SUS-92): mod główny, opcjonalnie wersja, DLL z katalogu, DLL z GitHuba.</summary>
public sealed record PackSpec(PackVariant Variant, string MainMod, string? Version, string[] CatalogDlls, string? GithubDllUrl, string[] Expect)
{
    public string Name => $"SUS-92 E2E {Variant}";
}

/// <summary>
/// Zestawy testowe tworzone kreatorem "Udostępnij" na produkcji raz na przebieg testów (wygasają po 30 dniach;
/// decyzja Bartka 2026-12-18: tworzone w każdym przebiegu). Kody trzymane w pamięci procesu testów.
/// </summary>
public static class PackFixtures
{
    public static readonly IReadOnlyDictionary<PackVariant, PackSpec> Specs = new Dictionary<PackVariant, PackSpec>
    {
        [PackVariant.Current] = new(PackVariant.Current, "Town of Us", null, [], null, ["Town of Us"]),
        [PackVariant.OlderVersion] = new(PackVariant.OlderVersion, "Endless Host Roles", "8.1.1", [], null, ["8.1.1"]),
        [PackVariant.CatalogDlls] = new(PackVariant.CatalogDlls, "Town of Us", null, ["LevelImposter", "Perfect Comms"], null,
            ["LevelImposter", "Perfect"]),
        [PackVariant.GithubDll] = new(PackVariant.GithubDll, "Town of Us", null, [],
            "https://github.com/AstralKitsune/AUnlocker/releases/download/v1.3.2/AUnlocker_v1.3.2.dll", ["AUnlocker"]),
    };

    private static readonly ConcurrentDictionary<PackVariant, string> Codes = new();

    public static string Code(PackVariant variant) =>
        Environment.GetEnvironmentVariable($"SUSMODDER_UI_E2E_PACK_{variant.ToString().ToUpperInvariant()}")
        ?? Codes.GetOrAdd(variant, v => Create(Specs[v]));

    private static string Create(PackSpec spec)
    {
        using var session = new AppSession($"pack-create-{spec.Variant}");
        var main = session.CompleteFirstRun();
        return RunCreator(session, main, spec)!;
    }

    /// <summary>
    /// Kreator "Udostępnij" z szuflady moda głównego aż do kodu zestawu. stop: warunek przerwania (np. widoczny "Ponów"
    /// po błędzie serwera) sprawdzany w każdym kroku; wtedy zwraca null i zostawia kreator otwarty.
    /// </summary>
    public static string? RunCreator(AppSession session, AutomationElement main, PackSpec spec, Func<bool>? stop = null)
    {
        ModFlows.Row(session, main, spec.MainMod).AsListBoxItem().Select();
        session.WaitForAny("ModSharePackButton").AsButton().Invoke();

        var handled = new HashSet<string>();
        for (var step = 0; step < 12; step++)
        {
            session.Artifact($"creator-step-{step}.txt", session.DumpAll());
            if (stop?.Invoke() == true) return null;
            var result = session.FindAllAny("PackResultCode").FirstOrDefault();
            if (result != null)
            {
                var code = result.AsTextBox().Text;
                session.FindAllAny("PackResultCloseButton").FirstOrDefault()?.AsButton().Invoke();
                session.Artifact("pack-code.txt", $"{spec.Name}: {code}");
                return code;
            }

            var title = session.FindAllAny("StepTitleText").FirstOrDefault()?.Name ?? $"step {step}";
            if (title == "Wykonanie")
            {
                // Na początku wykonania przycisk główny bywa chwilę aktywny ("Dalej") i kliknięcie zatrzymuje kreator:
                // czekamy na koniec: kod zestawu, błąd z "Spróbuj ponownie" (stop) albo "Zakończ" / "Zamknij".
                var end = Retry.WhileNull(() =>
                        session.FindAllAny("PackResultCode").Length > 0 || stop?.Invoke() == true ? "result"
                        : session.FindAllAny("PrimaryButton").FirstOrDefault(b => b.IsEnabled && b.Name is "Zakończ" or "Zamknij")?.Name,
                    TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1), ignoreException: true).Result;
                if (end == "Zamknij") session.Artifact($"creator-failed-{step}.txt", session.DumpAll());
                Assert.True(end is "result" or "Zakończ", $"{spec.Name}: pack execution did not finish ({end ?? "timeout"}, see creator-failed-{step}.txt)");
                if (end == "Zakończ") session.FindAllAny("PrimaryButton").First().AsButton().Invoke();
                Retry.WhileTrue(() => session.FindAllAny("PackResultCode").Length == 0 && stop?.Invoke() != true,
                    TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), ignoreException: true);
                continue;
            }
            if (handled.Add(title)) FillStep(session, spec);

            // "Wykonanie": kreator wysyła zestaw na serwer, przycisk jest zablokowany do końca (albo pojawia się wynik).
            var primary = Retry.WhileNull(() => session.FindAllAny("PackResultCode").Length > 0 || stop?.Invoke() == true
                    ? null
                    : session.FindAllAny("PrimaryButton").FirstOrDefault(b => b.IsEnabled),
                TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1), ignoreException: true).Result;
            if (session.FindAllAny("PackResultCode").Length > 0 || stop?.Invoke() == true) continue;
            if (primary == null) session.Artifact($"creator-stuck-{step}.txt", session.DumpAll());
            Assert.True(primary != null, $"{spec.Name}: creator step '{title}' cannot continue (see creator-stuck-{step}.txt)");
            primary!.AsButton().Invoke();
            Retry.WhileTrue(() => session.FindAllAny("PackResultCode").Length == 0 && stop?.Invoke() != true
                                  && session.FindAllAny("StepTitleText").FirstOrDefault()?.Name == title,
                TimeSpan.FromMinutes(3), TimeSpan.FromMilliseconds(500), ignoreException: true);
        }
        throw new TimeoutException($"{spec.Name}: no pack code after the creator");
    }

    /// <summary>
    /// Usuwa z "Udostępnionych zestawów" wszystkie zestawy testowe ("SUS-92 E2E...") tego twórcy. Backend liczy twórcę
    /// po identyfikatorze sprzętu maszyny i dopuszcza 10 aktywnych zestawów, więc przebiegi muszą po sobie sprzątać.
    /// Zwraca liczbę usuniętych; zestawów, których usunąć się nie da, nie rusza (lista w artefakcie).
    /// </summary>
    public static int CleanupSharedTestPacks()
    {
        using var session = new AppSession("pack-cleanup");
        var main = session.CompleteFirstRun();
        session.WaitFor(main, "MoreMenuButton").AsButton().Invoke();
        session.WaitForAny("FabModPacksToggle").AsButton().Invoke();
        session.WaitForAny("SharedPacksMenuItem").AsButton().Invoke();

        var deleted = 0;
        for (var attempt = 0; attempt < 15; attempt++)
        {
            Thread.Sleep(TimeSpan.FromSeconds(3)); // lista ładuje się z API
            var item = session.FindAllAny("SharedPackItem").FirstOrDefault(i => i.Name.StartsWith("SUS-92 E2E", StringComparison.Ordinal));
            session.Artifact($"shared-packs-{attempt}.txt", session.DumpAll());
            if (item == null) break;
            var delete = item.FindFirstDescendant(cf => cf.ByAutomationId("SharedPackDeleteButton"));
            if (delete is not { IsEnabled: true }) break; // usunięcie zablokowane (np. brak tokenu): zostaje do ręcznego sprzątania
            var before = CountTestPacks(session);
            delete.AsButton().Invoke();
            Retry.WhileNull(() => session.FindAllAny("InlineDialogPrimaryButton").FirstOrDefault() ?? session.FindAllAny("ConfirmButton").FirstOrDefault(),
                TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result?.AsButton().Invoke();
            var removed = Retry.WhileFalse(() => CountTestPacks(session) < before, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), ignoreException: true).Result;
            if (!removed) { session.Artifact("cleanup-refused.txt", session.DumpAll()); break; } // backend odmówił usunięcia
            deleted++;
        }
        session.Artifact("cleanup.txt", $"deleted attempts: {deleted}, left: {CountTestPacks(session)}");
        return deleted;
    }

    private static int CountTestPacks(AppSession session) =>
        session.FindAllAny("SharedPackItem").Count(i => i.Name.StartsWith("SUS-92 E2E", StringComparison.Ordinal));

    private static void FillStep(AppSession session, PackSpec spec)
    {
        var goal = session.FindAllAny("GoalFriendsOption").FirstOrDefault();
        if (goal != null) goal.AsRadioButton().IsChecked = true;

        var mainList = session.FindAllAny("MainModList").FirstOrDefault();
        if (mainList != null)
        {
            var item = mainList.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem))
                .FirstOrDefault(i => i.Name.StartsWith(spec.MainMod + " (v", StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"main mod '{spec.MainMod}' not in the creator list");
            item.AsListBoxItem().Select();
            if (spec.Version != null) SelectVersion(session, spec.Version);
        }

        if (session.FindAllAny("UseGithubDllCheck").FirstOrDefault() is { } githubToggle)
        {
            foreach (var dll in spec.CatalogDlls)
            {
                var box = session.TopLevelWindows().SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.CheckBox)))
                    .FirstOrDefault(c => c.Name.StartsWith(dll + " v", StringComparison.Ordinal))
                    ?? throw new InvalidOperationException($"catalog DLL '{dll}' not offered by the creator");
                // Stanu pola wyboru Avalonii FlaUI nie odczyta ("Failed to get state of the toggle"): samo przełączenie.
                box.Patterns.Toggle.Pattern.Toggle();
            }
            if (spec.GithubDllUrl != null) AddGithubDll(session, githubToggle, spec.GithubDllUrl);
        }

        var name = session.FindAllAny("PackNameBox").FirstOrDefault();
        if (name != null) name.AsTextBox().Text = spec.Name;
    }

    private static void SelectVersion(AppSession session, string version)
    {
        var combo = session.WaitForAny("VersionCombo").AsComboBox();
        // Pozycje to napisy "wersja (...)"; rozwinięta lista Avalonii jest osobnym oknem (popup), więc szukamy we wszystkich.
        var item = Retry.WhileNull(() =>
            {
                combo.Expand();
                return session.TopLevelWindows()
                    .SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem)))
                    .FirstOrDefault(i => i.Name.StartsWith($"v{version} ", StringComparison.Ordinal) || i.Name.StartsWith(version + " ", StringComparison.Ordinal));
            }, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        if (item == null)
        {
            session.Artifact("version-combo.txt", session.DumpAll());
            throw new InvalidOperationException($"version {version} not in the creator version list (see version-combo.txt)");
        }
        item.AsListBoxItem().Select();
        combo.Collapse();
    }

    private static void AddGithubDll(AppSession session, AutomationElement toggle, string url)
    {
        toggle.Patterns.Toggle.Pattern.Toggle();
        session.WaitForAny("AddGithubDllButton").AsButton().Invoke();
        session.WaitForAny("GithubUrlBox").AsTextBox().Text = url;
        // Dwie fazy: adres -> "Dalej" (sprawdzenie adresu) -> nazwa i wersja -> "Potwierdź"; wypełniamy tylko puste pola.
        session.WaitForAny("GithubSubConfirmButton").AsButton().Invoke();
        var nameBox = session.WaitForAny("GithubNameBox", TimeSpan.FromSeconds(60)).AsTextBox();
        if (string.IsNullOrWhiteSpace(nameBox.Text)) nameBox.Text = "AUnlocker";
        var versionBox = session.WaitForAny("GithubVersionBox").AsTextBox();
        if (string.IsNullOrWhiteSpace(versionBox.Text)) versionBox.Text = "1.3.2";
        session.WaitForAny("GithubSubConfirmButton").AsButton().Invoke();
    }
}
