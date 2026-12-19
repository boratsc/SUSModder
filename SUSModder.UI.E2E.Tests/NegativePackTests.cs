using System.Net;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Ścieżki negatywne zestawów: zły lub nieistniejący kod, zestaw wygasły, nieinstalowalny (skan), wskazujący brakującą wersję
/// moda, błąd serwera przy tworzeniu (bez ślepego ponownego wysłania). Niezmienniki jak w NegativeInstallTests: brak fałszywego sukcesu i instancji, informacja dla użytkownika.
/// </summary>
[Trait("Area", "Modpacks")]
public class NegativePackTests
{
    [Theory]
    [InlineData("neg-code-format", "ABC")]
    [InlineData("neg-code-unknown", "ZZZZ-ZZZZ-ZZZZ")]
    public void BadCode_UserInformed_NothingInstalled(string name, string code)
    {
        using var session = new AppSession(name);
        var main = session.CompleteFirstRun();
        EnterCode(session, main, code);
        ModFlows.ExpectErrorFeedback(session, main, TimeSpan.FromSeconds(60), "uia-feedback.txt");
        AssertNothingInstalled(session, main);
    }

    [Fact]
    public async Task ExpiredPack_UserInformed()
    {
        await using var backend = new FaultyBackend().Fail("pack-410", r => FaultyBackend.Path(r).StartsWith("modpacks/"), HttpStatusCode.Gone);
        using var session = new AppSession("neg-pack-expired", backend.Environment);
        var main = session.CompleteFirstRun();
        EnterCode(session, main, "EXPR-DZZZ-ZZZZ"); // poprawny format kodu (bez 0, 1, I, O), inaczej aplikacja odrzuci go lokalnie
        ModFlows.ExpectErrorFeedback(session, main, TimeSpan.FromSeconds(60), "uia-feedback.txt");
        Assert.True(backend.Hits.GetValueOrDefault("pack-410") > 0, "pack request did not go through the fault proxy");
        AssertNothingInstalled(session, main);
    }

    [Fact]
    public async Task PackNotInstallable_InstallBlocked()
    {
        var code = PackFixtures.Code(PackVariant.Current);
        await using var backend = new FaultyBackend().RewriteJson("not-installable", r => FaultyBackend.Path(r).StartsWith("modpacks/"), j =>
        {
            FaultyBackend.SetEverywhere(j, "installable", _ => JsonValue.Create(false));
            FaultyBackend.SetEverywhere(j, "vtStatus", _ => JsonValue.Create("malicious"));
            return j;
        });
        using var session = new AppSession("neg-pack-not-installable", backend.Environment);
        var main = session.CompleteFirstRun();
        EnterCode(session, main, code);

        var install = Retry.WhileNull(() => session.FindAllAny("PackPreviewInstallButton").FirstOrDefault(),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        // Zestaw z installable=false ma w podglądzie od razu nieaktywne "Zainstaluj" (SUS-94); przy aktywnym przycisku blokada przychodzi po kliknięciu
        // (tekst w podglądzie).
        if (install is { IsEnabled: true }) install.AsButton().Invoke();
        if (install is null or { IsEnabled: true })
            ModFlows.ExpectErrorFeedback(session, main, TimeSpan.FromSeconds(60), "uia-feedback.txt");
        session.Artifact("uia-not-installable.txt", session.DumpAll());
        Assert.True(backend.Hits.GetValueOrDefault("not-installable") > 0, "pack request did not go through the fault proxy");
        AssertNothingInstalled(session, main);
    }

    [Fact]
    public async Task PackPointsToMissingModVersion_NoFalseSuccess()
    {
        var code = PackFixtures.Code(PackVariant.Current);
        await using var backend = new FaultyBackend().RewriteJson("missing-version", r => FaultyBackend.Path(r).StartsWith("modpacks/"),
            j => FaultyBackend.SetEverywhere(j, "fullModVersion", _ => JsonValue.Create("0.0.0-e2e-missing")));
        using var session = new AppSession("neg-pack-missing-version", backend.Environment);
        var main = session.CompleteFirstRun();
        EnterCode(session, main, code);
        var install = session.WaitForAny("PackPreviewInstallButton", TimeSpan.FromSeconds(60));
        if (install.IsEnabled) install.AsButton().Invoke();
        ModFlows.ExpectErrorFeedback(session, main, TimeSpan.FromMinutes(5), "uia-feedback.txt");
        Assert.True(backend.Hits.GetValueOrDefault("missing-version") > 0, "pack request did not go through the fault proxy");
        Assert.Null(ModFlows.FindPackMap(session.ModsRoot, PackFixtures.Specs[PackVariant.Current].Name));
    }

    [Fact]
    public async Task CreatePackServerError_RetryWithSameKey_CreatesExactlyOnePack()
    {
        await using var backend = new FaultyBackend().Fail("create-500",
            r => r.Method == "POST" && FaultyBackend.Path(r) == "modpacks", HttpStatusCode.InternalServerError);
        // Trwały katalog magazynu zestawów: token właściciela zostaje tam, więc zestaw da się potem usunąć (limit 10 na maszynę).
        string? code = null;
        try
        {
        using (var session = new AppSession("neg-pack-create-500", backend.Environment, dataRoot: Path.Combine(PackFixtures.StoreDir, "data")))
        {
            var main = PackFixtures.OpenOrFirstRun(session);
            var spec = PackFixtures.Specs[PackVariant.Current] with { Variant = PackVariant.Current };

            Assert.Null(PackFixtures.RunCreator(session, main, spec, stop: () => session.FindAllAny("RetryButton").Length > 0));
            session.Artifact("uia-create-error.txt", session.DumpAll());
            Assert.True(backend.Hits.GetValueOrDefault("create-500") > 0, "pack creation did not go through the fault proxy");
            Assert.NotNull(session.FindAllAny("ErrorText").FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Name)));

            // SUS-95: wynik 500 jest niepewny, ale ponowienie idzie z tym samym clientRequestId, więc jest bezpieczne
            // i ma dokończyć zestaw (jedno nowe POST, kod zestawu na ekranie).
            backend.Remove("create-500");
            var postsBefore = backend.Requests.Count(r => r == "POST modpacks");
            session.WaitForAny("RetryButton").AsButton().Invoke();
            // Koniec etapu "Wykonanie": "Zakończ" prowadzi do ekranu z kodem zestawu.
            var finish = Retry.WhileNull(() => session.FindAllAny("PrimaryButton").FirstOrDefault(b => b.IsEnabled && b.Name == "Zakończ"),
                TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1), ignoreException: true).Result;
            finish?.AsButton().Invoke();
            var result = Retry.WhileNull(() => session.FindAllAny("PackResultCode").FirstOrDefault(), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), ignoreException: true).Result;
            session.Artifact("uia-after-retry.txt", session.DumpAll());
            Assert.NotNull(result);
            code = result!.AsTextBox().Text;
            Assert.Equal(postsBefore + 1, backend.Requests.Count(r => r == "POST modpacks"));
            session.FindAllAny("PackResultCloseButton").FirstOrDefault()?.AsButton().Invoke();
        }
        }
        finally
        {
            // Tylko utworzony tu zestaw: bez kodu sprzątanie bez filtra usunęłoby też stałe zestawy magazynu.
            if (code != null) PackFixtures.CleanupSharedTestPacks(onlyCode: code);
        }
    }

    private static void EnterCode(AppSession session, AutomationElement main, string code)
    {
        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        session.WaitForAny("HintEnterPackCodeButton").AsButton().Invoke();
        session.WaitForAny("PackCodeBox").AsTextBox().Text = code;
        session.WaitForAny("PackCodeOkButton").AsButton().Invoke();
    }

    private static void AssertNothingInstalled(AppSession session, AutomationElement main)
    {
        Thread.Sleep(TimeSpan.FromSeconds(5));
        Assert.Null(ModFlows.FindInstance(session.ModsRoot));
        Assert.False(session.App.HasExited, "the app exited");
    }
}
