using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>SUS-92: pierwsze uruchomienie na czystym katalogu danych: język, platforma, okno główne.</summary>
[Trait("Area", "FirstRun")]
public class FirstRunTests
{
    [Fact]
    public void FirstRun_PolishSteam_ReachesMainWindow()
    {
        using var session = new AppSession("first-run");
        var splash = session.MainWindow();

        session.WaitFor(splash, "LanguagePolish", TimeSpan.FromSeconds(60)).AsButton().Invoke();
        session.WaitFor(splash, "PlatformSteam", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        // Po konfiguracji splash znika, a aplikacja otwiera MainWindow (osobne okno najwyższego poziomu).
        var main = Retry.WhileNull(
            () => session.TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
            TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(1)).Result;

        var dump = new System.Text.StringBuilder();
        foreach (var w in session.TopLevelWindows())
            dump.AppendLine($"=== window \"{w.Title}\" class={w.ClassName}").Append(AppSession.DumpTree(w));
        var path = session.Artifact("uia-tree-main.txt", dump.ToString());

        Assert.True(main != null, $"MainWindow did not appear; tree: {path}");
    }
}
