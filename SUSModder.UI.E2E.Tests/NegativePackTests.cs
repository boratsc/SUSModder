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
        // Zestaw bez własnej zawartości ma w podglądzie zawsze aktywne "Zainstaluj"; blokada przychodzi przy kliknięciu
        // (tekst w podglądzie). Zablokowany przycisk też jest poprawny.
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
    public async Task CreatePackServerError_UserInformed_NoBlindDuplicate()
    {
        await using var backend = new FaultyBackend().Fail("create-500",
            r => r.Method == "POST" && FaultyBackend.Path(r).StartsWith("modpacks"), HttpStatusCode.InternalServerError);
        using var session = new AppSession("neg-pack-create-500", backend.Environment);
        var main = session.CompleteFirstRun();
        var spec = PackFixtures.Specs[PackVariant.Current] with { Variant = PackVariant.Current };

        var code = PackFixtures.RunCreator(session, main, spec, stop: () => session.FindAllAny("RetryButton").Length > 0);
        session.Artifact("uia-create-error.txt", session.DumpAll());
        Assert.Null(code);
        Assert.True(backend.Hits.GetValueOrDefault("create-500") > 0, "pack creation did not go through the fault proxy");

        Assert.NotNull(session.FindAllAny("ErrorText").FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Name)));

        // Wynik 500 jest niepewny (zestaw mógł powstać): kreator świadomie nie wysyła go drugi raz "w ciemno", także po
        // "Spróbuj ponownie". Sprawdzamy brak duplikatu; czy "Spróbuj ponownie" ma tu w ogóle być aktywne, to pytanie produktowe.
        backend.Remove("create-500");
        var postsBefore = backend.Requests.Count(r => r.StartsWith("POST modpacks", StringComparison.Ordinal));
        session.WaitForAny("RetryButton").AsButton().Invoke();
        Thread.Sleep(TimeSpan.FromSeconds(20));
        session.Artifact("uia-after-retry.txt", session.DumpAll());
        Assert.Equal(postsBefore, backend.Requests.Count(r => r.StartsWith("POST modpacks", StringComparison.Ordinal)));
        Assert.NotNull(session.FindAllAny("ErrorText").FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Name)));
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
