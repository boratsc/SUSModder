using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Dll-03: po instalacji full moda "Dodaj DLL..." -> wybór dodatku -> plik DLL w BepInEx/plugins instancji.</summary>
[Trait("Area", "Dll")]
public class DllInstallTests
{
    [Fact]
    public void AddDllAfterInstall_PutsPluginIntoInstance()
    {
        using var session = new AppSession("dll-install");
        var main = session.CompleteFirstRun();
        ModFlows.InstallFromRow(session, main);
        var instanceDir = ModFlows.FindInstance(session.ModsRoot)!;
        var before = ModFlows.PluginFiles(instanceDir);

        session.WaitFor(main, "PostInstallAddDllButton").AsButton().Invoke();
        var dll = session.WaitForAny("DllSelectCheckBox", TimeSpan.FromSeconds(60)).AsCheckBox();
        var dllName = dll.Name;
        dll.IsChecked = true;
        session.WaitForAny("DllApplyButton").AsButton().Invoke();

        var added = Retry.WhileNull(() => ModFlows.PluginFiles(instanceDir).Except(before).FirstOrDefault(),
            TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-dll.txt", session.DumpAll());
        Assert.True(added != null, $"DLL '{dllName}' did not appear in BepInEx/plugins (see uia-after-dll.txt)");

        using var stream = File.OpenRead(added!);
        Assert.True(stream.ReadByte() == 'M' && stream.ReadByte() == 'Z', $"{added} is not a PE file");
        session.WaitForAny("DllDoneCloseButton", TimeSpan.FromMinutes(2)).AsButton().Invoke();
    }
}
