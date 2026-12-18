namespace SUSModder.UI.E2E.Tests;

/// <summary>SUS-92 spike: czy drzewo UIA Avalonii 12 wystarcza do sterowania aplikacją z FlaUI.</summary>
[Trait("Area", "Shell")]
public class SmokeTests
{
    [Fact]
    public void Launch_ShowsMainWindow_AndExposesUiaTree()
    {
        using var session = new AppSession("smoke");
        var window = session.MainWindow();
        // Pierwsze uruchomienie: dajemy aplikacji chwilę na start, migracje i dialogi powitalne.
        Thread.Sleep(TimeSpan.FromSeconds(15));

        var dump = new System.Text.StringBuilder();
        foreach (var w in session.TopLevelWindows())
            dump.AppendLine($"=== window \"{w.Title}\"").Append(AppSession.DumpTree(w));
        var path = session.Artifact("uia-tree.txt", dump.ToString());

        Assert.Contains("SUSModder", window.Title);
        Assert.True(Directory.Exists(Path.Combine(session.DataRoot, "Roaming", "SUSModder")),
            $"app did not write to the isolated data root; tree: {path}");
    }
}
