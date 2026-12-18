using System.Net;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Ścieżki negatywne instalacji moda: backend zwraca błąd albo złe dane (FaultyBackend przed prawdziwym API).
/// Niezmienniki każdego scenariusza: aplikacja żyje, nie ma fałszywego sukcesu ani instancji po porażce, użytkownik dostaje
/// informację o błędzie. Złamanie niezmiennika to kandydat na błąd aplikacji (4.1.0), nie powód do zmiany testu.
/// </summary>
[Trait("Area", "Install")]
public class NegativeInstallTests
{
    private const string Mod = "Town of Us";   // id 1 w katalogu, gra 2026-6-5
    private const string ModGame = "2026-6-5";

    [Fact]
    public async Task BackendDown_AppStarts_ShowsCachedCatalogOrOfflineHint()
    {
        await using var backend = new FaultyBackend().Fail("all-500", _ => true, HttpStatusCode.InternalServerError);
        using var session = new AppSession("neg-backend-down", backend.Environment);
        var main = session.CompleteFirstRun();
        Thread.Sleep(TimeSpan.FromSeconds(15));

        // Wiersz "AmongUs" to lokalna vanilla, nie katalog: liczą się tylko mody.
        int CatalogRows() => main.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem)).Count(r => r.Name != "AmongUs");
        var rows = CatalogRows();
        var hint = main.FindFirstDescendant(cf => cf.ByAutomationId("CatalogOfflineTitle"));
        session.Artifact("uia-backend-down.txt", $"rows={rows} hint={hint != null}\n{session.DumpAll()}");
        Assert.True(backend.Hits.GetValueOrDefault("all-500") > 0, "the app never called the backend through the fault proxy");
        Assert.False(session.App.HasExited, "the app exited with the backend down");
        Assert.True(rows > 0 || hint != null, "empty catalog without telling the user the backend is unavailable (see uia-backend-down.txt)");

        // SUS-97: po powrocie backendu "Spróbuj ponownie" ma wczytać katalog bez restartu.
        if (rows > 0) return;
        backend.Remove("all-500");
        session.WaitFor(main, "CatalogOfflineRetryButton").AsButton().Invoke();
        var loaded = Retry.WhileFalse(() => CatalogRows() > 0, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(2), ignoreException: true).Result;
        session.Artifact("uia-backend-back.txt", $"rows={CatalogRows()}\n{session.DumpAll()}");
        Assert.True(loaded, "catalog still empty after the backend came back and the user clicked retry (see uia-backend-back.txt)");
    }

    [Fact]
    public async Task ModDownload404_NoInstance_UserInformed()
    {
        await using var backend = new FaultyBackend().Fail("download-404", "downloads/mod/", HttpStatusCode.NotFound);
        await InstallExpectingFailure(backend, "neg-download-404", "download-404");
    }

    [Fact]
    public async Task WrongSha256FromApi_InstallRefused()
    {
        await using var backend = new FaultyBackend().RewriteJson("bad-sha", r => FaultyBackend.Path(r).StartsWith("catalog"),
            j => FaultyBackend.SetEverywhere(j, "sha256", v => v == null ? null : JsonValue.Create(new string('0', 64))));
        await InstallExpectingFailure(backend, "neg-bad-sha", "bad-sha");
    }

    [Fact]
    public async Task CorruptedModArchive_InstallRefused()
    {
        await using var backend = new FaultyBackend().RewriteBytes("corrupt-zip", "downloads/mod/", bytes =>
        {
            for (var i = bytes.Length / 3; i < bytes.Length / 3 + 4096 && i < bytes.Length; i++) bytes[i] ^= 0x5A;
            return bytes;
        });
        await InstallExpectingFailure(backend, "neg-corrupt-zip", "corrupt-zip");
    }

    [Fact]
    public async Task WrongVanillaVersionForMod_NoFalseSuccess()
    {
        // API twierdzi, że Town of Us wymaga wersji gry, której nie ma (2019-1-1): vanilla dla niej nie istnieje.
        await using var backend = new FaultyBackend().RewriteJson("wrong-vanilla", r => FaultyBackend.Path(r).StartsWith("catalog"),
            j => FaultyBackend.ReplaceStrings(j, ModGame, "2019-1-1"));
        await InstallExpectingFailure(backend, "neg-wrong-vanilla", "wrong-vanilla");
    }

    [Fact]
    public async Task MalformedCatalogItem_OtherModsStillListed()
    {
        // Pozycja Town of Us bez wariantów i wersji, a inna bez nazwy: reszta katalogu ma działać.
        await using var backend = new FaultyBackend().RewriteJson("malformed", r => FaultyBackend.Path(r) == "catalog", j =>
        {
            foreach (var item in j["data"]!.AsArray().OfType<JsonObject>())
            {
                if (item["name"]?.GetValue<string>() == Mod) { item.Remove("variants"); item.Remove("currentVersion"); item.Remove("amongVersion"); }
                else if (item["name"]?.GetValue<string>() == "Stellar Roles") item["name"] = null;
            }
            return j;
        });
        using var session = new AppSession("neg-malformed", backend.Environment);
        var main = session.CompleteFirstRun();
        var other = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.ListItem).And(cf.ByName("Syzyfowy ToU"))),
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-malformed.txt", session.DumpAll());
        Assert.True(backend.Hits.GetValueOrDefault("malformed") > 0, "catalog was not served through the fault proxy");
        Assert.False(session.App.HasExited, "the app exited on a malformed catalog item");
        Assert.True(other != null, "a malformed catalog item hid the rest of the catalog (see uia-malformed.txt)");
    }

    private static Task InstallExpectingFailure(FaultyBackend backend, string name, string rule)
    {
        using var session = new AppSession(name, backend.Environment);
        var main = session.CompleteFirstRun();
        var row = ModFlows.Row(session, main, Mod);
        var install = row.FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton"));
        if (install == null)
        {
            // Zepsute dane mogą ukryć szybkie "Instaluj" (np. brak wersji): wtedy z szuflady moda.
            row.AsListBoxItem().Select();
            install = session.WaitForAny("InstallVersionSplit").FindFirstDescendant(cf => cf.ByAutomationId("PART_PrimaryButton"));
        }
        install!.AsButton().Invoke();

        var feedback = ModFlows.ExpectErrorFeedback(session, main, TimeSpan.FromMinutes(5), "uia-feedback.txt");
        Assert.True(backend.Hits.GetValueOrDefault(rule) > 0, $"fault rule '{rule}' never fired (the scenario tested nothing)");
        // Po porażce (także po odmowie ponowienia) w katalogu modów nie może zostać instancja.
        if (feedback == "inline dialog") session.FindAllAny("InlineDialogSecondaryButton").FirstOrDefault()?.AsButton().Invoke();
        Thread.Sleep(TimeSpan.FromSeconds(5));
        session.Artifact("uia-after-failure.txt", session.DumpAll());
        Assert.Null(ModFlows.FindInstance(session.ModsRoot));
        Assert.Null(main.FindFirstDescendant(cf => cf.ByClassName("PostInstallSuccessView")));
        Assert.False(session.App.HasExited, "the app exited after the failed install");
        return Task.CompletedTask;
    }
}
