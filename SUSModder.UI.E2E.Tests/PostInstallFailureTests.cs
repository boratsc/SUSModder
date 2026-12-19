using System.Net;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Install-13: panel porażki instalacji: "Kopiuj log" do schowka, "Wsparcie AI" otwiera panel analizy.</summary>
[Trait("Area", "Install")]
public class PostInstallFailureTests
{
    [Fact]
    public async Task FailurePanel_CopiesLogToClipboard_AndOpensAiSupport()
    {
        await using var backend = new FaultyBackend().Fail("download-404", "downloads/mod/", HttpStatusCode.NotFound);
        using var session = new AppSession("post-install-failure", backend.Environment);
        var main = session.CompleteFirstRun();
        ModFlows.Row(session, main).FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton"))!.AsButton().Invoke();

        // Pytanie o ponowienie pobrania: "Nie" prowadzi do panelu porażki.
        session.WaitForAny("InlineDialogSecondaryButton", TimeSpan.FromMinutes(5)).AsButton().Invoke();
        var panel = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByClassName("PostInstallFailureView")),
            TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-failure-panel.txt", session.DumpAll());
        Assert.True(panel != null, "no failure panel after declining the retry (see uia-failure-panel.txt)");

        session.WaitFor(panel!, "PostInstallFailureDetails").FindFirstDescendant(cf => cf.ByAutomationId("ExpanderHeader"))!
            .AsToggleButton().Toggle();
        var log = session.WaitFor(panel!, "PostInstallFailureLog").AsTextBox().Text;
        Assert.False(string.IsNullOrWhiteSpace(log), "failure log is empty");

        Native.ClearClipboard();
        session.WaitFor(panel!, "PostInstallCopyLogButton").AsButton().Invoke();
        var copied = Retry.WhileNull(() => Native.ReadClipboardText(), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250)).Result;
        Assert.Equal(Normalize(log), Normalize(copied ?? ""));

        session.WaitFor(panel!, "PostInstallAiSupportButton").AsButton().Invoke();
        session.WaitForAny("AiSupportAcceptPrivacyButton"); // panel wsparcia AI, bez wysyłania analizy
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Trim();
}
