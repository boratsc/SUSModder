using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Jednorazowe utworzenie stałego zestawu testowego na produkcji (kreator "Udostępnij" z szuflady moda).
/// Publikuje zestaw na susmodder.app, więc działa tylko z SUSMODDER_UI_E2E_CREATE_PACK=1; kod trafia do pack-code.txt
/// i jako domyślny do ModPackTests. Zestaw utworzono 2026-12-18 za zgodą Bartka (SUS-92).
/// </summary>
[Trait("Area", "Modpacks")]
public class ModPackCreateTests
{
    [Fact]
    public void CreateSharedTestPack_ShowsCode()
    {
        if (Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_CREATE_PACK") != "1")
            Assert.Skip("publishes a pack on production: set SUSMODDER_UI_E2E_CREATE_PACK=1 to create the shared test pack");

        using var session = new AppSession("pack-create");
        var main = session.CompleteFirstRun();
        ModFlows.InstallFromRow(session, main);
        session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();
        session.WaitForAny("ModSharePackButton").AsButton().Invoke();

        string? code = null;
        for (var step = 0; step < 12 && code == null; step++)
        {
            session.Artifact($"creator-step-{step}.txt", session.DumpAll());
            var result = session.FindAllAny("PackResultCode").FirstOrDefault();
            if (result != null) { code = result.AsTextBox().Text; break; }

            var goal = session.FindAllAny("GoalFriendsOption").FirstOrDefault();
            if (goal != null && goal.AsRadioButton().IsChecked != true) goal.AsRadioButton().IsChecked = true;
            var name = session.FindAllAny("PackNameBox").FirstOrDefault();
            if (name != null && string.IsNullOrWhiteSpace(name.AsTextBox().Text)) name.AsTextBox().Text = "SUS-92 E2E";

            var title = session.FindAllAny("StepTitleText").FirstOrDefault()?.Name;
            var primary = session.WaitForAny("PrimaryButton");
            Assert.True(primary.IsEnabled, $"creator step {step} ({title}) cannot continue (see creator-step-{step}.txt)");
            primary.AsButton().Invoke();
            // Następny krok albo wynik (publikacja na serwerze trwa chwilę).
            Retry.WhileTrue(() => session.FindAllAny("PackResultCode").Length == 0
                                  && session.FindAllAny("StepTitleText").FirstOrDefault()?.Name == title,
                TimeSpan.FromSeconds(90), TimeSpan.FromMilliseconds(500), ignoreException: true);
        }

        Assert.False(string.IsNullOrWhiteSpace(code), "no pack code after the creator (see creator-step-*.txt)");
        session.Artifact("pack-code.txt", code!);
    }
}
