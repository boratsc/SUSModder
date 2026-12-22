using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Catalog-11: "Utwórz skrót" w szufladzie zainstalowanego moda tworzy plik .lnk na pulpicie.</summary>
[Trait("Area", "Catalog")]
public class ShortcutTests
{
    [Fact]
    public void CreateShortcut_PutsLnkOnDesktop()
    {
        // Pulpit nie jest przekierowany do katalogu przebiegu: zachowujemy cudzy skrót o tej nazwie i sprzątamy po sobie.
        var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), $"{ModFlows.ModName}.lnk");
        var backup = File.Exists(lnk) ? lnk + $".e2e-backup-{Guid.NewGuid():N}" : null;
        if (backup != null) File.Move(lnk, backup);
        try
        {
            using var session = new AppSession("shortcut");
            var main = session.CompleteFirstRun();
            ModFlows.InstallFromRow(session, main);
            session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();

            session.WaitForAny("ModMoreButton").AsButton().Invoke();
            session.WaitForAny("ModCreateShortcutMenuItem").AsMenuItem().Invoke();

            var created = Retry.WhileFalse(() => File.Exists(lnk) && new FileInfo(lnk).Length > 0, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(250)).Result;
            session.Artifact("uia-after-shortcut.txt", session.DumpAll());
            Assert.True(created, $"no shortcut at {lnk}");
        }
        finally
        {
            File.Delete(lnk);
            if (backup != null) File.Move(backup, lnk);
        }
    }
}
