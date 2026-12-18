namespace SUSModder.UI.E2E.Tests;

/// <summary>FirstRun-01: pierwsze uruchomienie na czystym katalogu danych, w obu językach.</summary>
[Trait("Area", "FirstRun")]
public class FirstRunTests
{
    [Theory]
    [InlineData("LanguagePolish", "Ustawienia")]
    [InlineData("LanguageEnglish", "Settings")]
    public void FirstRun_Steam_ReachesMainWindowInChosenLanguage(string languageId, string settingsLabel)
    {
        using var session = new AppSession($"first-run-{languageId}");
        var main = session.CompleteFirstRun(languageId);
        session.Artifact("uia-tree-main.txt", session.DumpAll());

        Assert.Equal(settingsLabel, session.WaitFor(main, "SettingsSidebarButton").Name);
    }
}
