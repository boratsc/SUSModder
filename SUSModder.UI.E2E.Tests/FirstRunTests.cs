using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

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

    /// <summary>FirstRun-02: dialog języka zamknięty bez wyboru -> język domyślny polski.</summary>
    [Fact]
    public void FirstRun_LanguageDialogClosed_DefaultsToPolish()
    {
        using var session = new AppSession("first-run-language-closed");
        var main = session.CompleteFirstRun(languageId: null);
        session.Artifact("uia-tree-main.txt", session.DumpAll());

        Assert.Equal("Ustawienia", session.WaitFor(main, "SettingsSidebarButton").Name);
    }

    /// <summary>FirstRun-03: dialog platformy zamknięty bez wyboru -> aplikacja się zamyka (wybór jest wymagany).</summary>
    [Fact]
    public void FirstRun_PlatformDialogClosed_AppExits()
    {
        using var session = new AppSession("first-run-platform-closed");
        var splash = session.MainWindow();
        session.WaitFor(splash, "LanguagePolish", TimeSpan.FromSeconds(60)).AsButton().Invoke();
        AppSession.CloseWindowOf(session.WaitFor(splash, "PlatformSteam", TimeSpan.FromSeconds(60)));

        var exited = Retry.WhileFalse(() => session.App.HasExited, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
        if (!exited) session.Artifact("uia-not-exited.txt", session.DumpAll());
        Assert.True(exited, "the app kept running after the platform dialog was closed without a choice");
    }
}
