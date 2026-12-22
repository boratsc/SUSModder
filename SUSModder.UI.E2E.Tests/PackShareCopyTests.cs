using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Modpacks-09: kreator "Udostępnij" kończy się kodem i linkiem, "Kopiuj kod" i "Kopiuj link" wkładają je do schowka.
/// Zestaw powstaje na produkcji w trwałym katalogu danych (token właściciela) i jest od razu usuwany (limit 10 aktywnych).
/// </summary>
[Trait("Area", "Modpacks")]
public class PackShareCopyTests
{
    [Fact]
    public void ShareResult_CopyCodeAndLink_ToClipboard()
    {
        string? code = null, link = null, copiedCode = null, copiedLink = null;
        string? Copy(AppSession session, string buttonId)
        {
            Native.ClearClipboard();
            session.WaitForAny(buttonId).AsButton().Invoke();
            return Retry.WhileNull(Native.ReadClipboardText, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250), ignoreException: true).Result;
        }

        try
        {
            using var session = new AppSession("pack-copy", dataRoot: Path.Combine(PackFixtures.StoreDir, "data"));
            var main = PackFixtures.OpenOrFirstRun(session);
            PackFixtures.RunCreator(session, main, PackFixtures.Specs[PackVariant.Current], onResult: c =>
            {
                code = c;
                link = session.WaitForAny("PackResultLink").AsTextBox().Text;
                copiedCode = Copy(session, "PackResultCopyCodeButton");
                copiedLink = Copy(session, "PackResultCopyLinkButton");
            });
        }
        finally
        {
            if (code != null) PackFixtures.TryDelete(code);
        }

        Assert.False(string.IsNullOrWhiteSpace(code), "no pack code on the result screen");
        Assert.Equal(code, copiedCode?.Trim());
        Assert.Contains(code!, link);
        Assert.Equal(link, copiedLink?.Trim());
    }
}
