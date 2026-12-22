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
        // Czysty DLL (wtyczka Bartka): AUnlocker serwer oznaczał jako podejrzany i blokował zestaw.
        [PackVariant.GithubDll] = new(PackVariant.GithubDll, "Town of Us", null, [],
            "https://github.com/boratsc/Mira-Stats-Exporter/releases/download/1.1.0/MiraStatsExporter.dll", ["MiraStatsExporter"]),
    };

    // Lazy: nieudane tworzenie zestawu jest zapamiętane na cały przebieg (inaczej każdy przypadek teorii tworzyłby kolejny
    // zestaw na produkcji i zjadał limit 10 aktywnych).
    private static readonly ConcurrentDictionary<PackVariant, Lazy<string>> Codes = new();

    /// <summary>
    /// Trwały magazyn zestawów testowych (vm201: C:\E2E-work\ui\pack-fixtures, poza katalogami przebiegów kasowanymi przez
    /// runner): codes.json z kodami i katalog danych aplikacji z tokenami właściciela, żeby odnawiany zestaw dało się usunąć.
    /// Backend liczy twórcę po maszynie i dopuszcza 10 aktywnych zestawów, a zestawy wygasają po 30 dniach.
    /// </summary>
    internal static string StoreDir => Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_PACK_STORE")
        ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_ROOT")
                                                               ?? Path.Combine(Path.GetTempPath(), "SUSModder-UI-E2E")))!, "pack-fixtures");

    public static string Code(PackVariant variant) =>
        Environment.GetEnvironmentVariable($"SUSMODDER_UI_E2E_PACK_{variant.ToString().ToUpperInvariant()}")
        ?? Codes.GetOrAdd(variant, v => new Lazy<string>(() => StoredValidCode(v) ?? Renew(Specs[v]))).Value;

    private static string CodesFile => Path.Combine(StoreDir, "codes.json");

    private static Dictionary<string, string> LoadCodes() =>
        File.Exists(CodesFile)
            ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CodesFile)) ?? new()
            : new();

    /// <summary>Kod z magazynu, jeśli zestaw jest gotowy i nie wygaśnie w ciągu doby (sprawdzenie w API).</summary>
    private static string? StoredValidCode(PackVariant variant)
    {
        if (!LoadCodes().TryGetValue(variant.ToString(), out var code)) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var data = System.Text.Json.Nodes.JsonNode.Parse(http.GetStringAsync($"https://susmodder.app/api/v2/modpacks/{code}").GetAwaiter().GetResult())?["data"];
            var expires = DateTimeOffset.Parse(data?["expiresAt"]?.GetValue<string>() ?? "2000-01-01");
            return data?["status"]?.GetValue<string>() == "ready" && expires > DateTimeOffset.UtcNow.AddDays(1) ? code : null;
        }
        catch (Exception) { return null; } // 404/410 albo brak sieci: odnowić
    }

    /// <summary>Tworzy zestaw w trwałym katalogu danych (token zostaje), zapisuje kod i usuwa poprzedni zestaw wariantu.</summary>
    private static string Renew(PackSpec spec)
    {
        var code = Create(spec);
        var codes = LoadCodes();
        codes.TryGetValue(spec.Variant.ToString(), out var previous);
        codes[spec.Variant.ToString()] = code;
        Directory.CreateDirectory(StoreDir);
        File.WriteAllText(CodesFile, System.Text.Json.JsonSerializer.Serialize(codes, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        if (previous != null) TryDelete(previous);
        return code;
    }

    private static string Create(PackSpec spec)
    {
        using var session = new AppSession($"pack-create-{spec.Variant}", dataRoot: Path.Combine(StoreDir, "data"));
        var main = OpenOrFirstRun(session);
        return RunCreator(session, main, spec)!;
    }

    internal static AutomationElement OpenOrFirstRun(AppSession session) =>
        Directory.Exists(Path.Combine(session.DataRoot, "Roaming", "SUSModder"))
            ? Retry.WhileNull(() => session.TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
                  TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result
              ?? throw new TimeoutException($"MainWindow did not appear\n{session.DumpAll()}")
            : session.CompleteFirstRun();

    /// <summary>Usuwa zestaw z listy "Udostępnione zestawy" w trwałym katalogu (z tokenem właściciela); błąd nie przerywa testów.</summary>
    internal static void TryDelete(string code)
    {
        try { CleanupSharedTestPacks(onlyCode: code); }
        catch (Exception) { /* zestaw wygaśnie sam po 30 dniach */ }
    }

    /// <summary>
    /// Kreator "Udostępnij" z szuflady moda głównego aż do kodu zestawu. stop: warunek przerwania (np. widoczny "Ponów"
    /// po błędzie serwera) sprawdzany w każdym kroku; wtedy zwraca null i zostawia kreator otwarty.
    /// onResult: sprawdzenia na ekranie wyniku (kod zestawu) przed jego zamknięciem.
    /// </summary>
    public static string? RunCreator(AppSession session, AutomationElement main, PackSpec spec, Func<bool>? stop = null,
        Action<string>? onResult = null)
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
                onResult?.Invoke(code);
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
    public static int CleanupSharedTestPacks(string? onlyCode = null)
    {
        using var session = new AppSession("pack-cleanup", dataRoot: Path.Combine(StoreDir, "data"));
        var main = OpenOrFirstRun(session);
        session.WaitFor(main, "MoreMenuButton").AsButton().Invoke();
        session.WaitForAny("FabModPacksToggle").AsButton().Invoke();
        session.WaitForAny("SharedPacksMenuItem").AsButton().Invoke();

        var deleted = 0;
        for (var attempt = 0; attempt < 15; attempt++)
        {
            Thread.Sleep(TimeSpan.FromSeconds(3)); // lista ładuje się z API
            session.Artifact($"shared-packs-{attempt}.txt", session.DumpAll());
            // Kafelek (Border) nie ma własnego elementu UIA: nazwa, kod i przyciski są rodzeństwem w liście, więc przycisk
            // "Usuń" należy do ostatniej nazwy zestawu przed nim.
            var delete = DeletableTestPacks(session, onlyCode).FirstOrDefault();
            if (delete == null) break; // brak zestawów testowych z tokenem na tej maszynie
            var before = CountTestPacks(session);
            delete.AsButton().Invoke();
            Retry.WhileNull(() => session.FindAllAny("InlineDialogPrimaryButton").FirstOrDefault() ?? session.FindAllAny("ConfirmButton").FirstOrDefault(),
                TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result?.AsButton().Invoke();
            var removed = Retry.WhileFalse(() => CountTestPacks(session) < before, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), ignoreException: true).Result;
            if (!removed) { session.Artifact("cleanup-refused.txt", session.DumpAll()); break; } // backend odmówił usunięcia
            deleted++;
        }
        session.Artifact("cleanup.txt", $"deleted: {deleted}, test packs left: {CountTestPacks(session)}");
        return deleted;
    }

    private static IEnumerable<AutomationElement> DeletableTestPacks(AppSession session, string? onlyCode)
    {
        foreach (var list in session.TopLevelWindows().SelectMany(w => w.FindAllDescendants(cf => cf.ByClassName("SharedPacksListView"))))
        {
            // Każdy kafelek ma kod zestawu; nazwą kafelka jest tekst tuż przed kodem. Dzięki temu przycisk nigdy nie trafi
            // do zestawu z innego kafelka (np. ręcznego zestawu Bartka bez prefiksu SUS-92 E2E).
            string? previousText = null, tileName = null, tileCode = null;
            foreach (var e in list.FindAllDescendants())
            {
                // Nie każdy element listy ma AutomationId/Name: ValueOrDefault zamiast wyjątku PropertyNotSupported.
                var cls = e.Properties.ClassName.ValueOrDefault;
                var text = e.Properties.Name.ValueOrDefault ?? "";
                if (cls == "TextBlock")
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(text, "^[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}$")) { tileName = previousText; tileCode = text; }
                    previousText = text;
                }
                else if (e.Properties.AutomationId.ValueOrDefault == "SharedPackDeleteButton" && e.IsEnabled
                         && tileName?.StartsWith("SUS-92 E2E", StringComparison.Ordinal) == true && (onlyCode == null || tileCode == onlyCode))
                    yield return e;
            }
        }
    }

    private static int CountTestPacks(AppSession session) =>
        session.TopLevelWindows().SelectMany(w => w.FindAllDescendants(cf => cf.ByClassName("TextBlock")))
            .Count(t => t.Name.StartsWith("SUS-92 E2E", StringComparison.Ordinal));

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
        if (string.IsNullOrWhiteSpace(nameBox.Text)) nameBox.Text = "MiraStatsExporter";
        var versionBox = session.WaitForAny("GithubVersionBox").AsTextBox();
        if (string.IsNullOrWhiteSpace(versionBox.Text)) versionBox.Text = "1.1.0";
        session.WaitForAny("GithubSubConfirmButton").AsButton().Invoke();
    }
}
