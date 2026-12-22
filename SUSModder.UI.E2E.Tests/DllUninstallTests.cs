using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Dll-05: DLL dodany do zainstalowanego moda -> zakładka DLL -> inspektor -> odznaczenie moda w celach -> "Zastosuj"
/// -> potwierdzenie -> plik DLL znika z BepInEx/plugins, pliki moda zostają.
/// </summary>
[Trait("Area", "Dll")]
public class DllUninstallTests
{
    [Fact]
    public void UncheckTarget_RemovesDllFromInstance_KeepsModFiles()
    {
        using var session = new AppSession("dll-uninstall");
        var main = session.CompleteFirstRun();
        ModFlows.InstallFromRow(session, main);
        var instanceDir = ModFlows.FindInstance(session.ModsRoot)!;
        var modFiles = ModFlows.PluginFiles(instanceDir);

        session.WaitFor(main, "PostInstallAddDllButton").AsButton().Invoke();
        var pick = session.WaitForAny("DllSelectCheckBox", TimeSpan.FromSeconds(60)).AsCheckBox();
        var dllName = pick.Name;
        pick.IsChecked = true;
        session.WaitForAny("DllApplyButton").AsButton().Invoke();
        var added = Retry.WhileNull(() => ModFlows.PluginFiles(instanceDir).Except(modFiles).FirstOrDefault(),
            TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        Assert.True(added != null, $"DLL '{dllName}' was not added, nothing to uninstall");
        session.WaitForAny("DllDoneCloseButton", TimeSpan.FromMinutes(2)).AsButton().Invoke();

        session.WaitFor(main, "DllAddonsTabButton").AsButton().Invoke();
        var row = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByAutomationId("DllModsListBox"))?
                .FindAllChildren(cf => cf.ByControlType(ControlType.ListItem))
                .FirstOrDefault(i => i.FindFirstDescendant(cf => cf.ByName(dllName)) != null),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        Assert.True(row != null, $"DLL '{dllName}' not in the DLL tab\n{session.DumpAll()}");
        row!.AsListBoxItem().Select();

        session.WaitForAny("DllTargetsToggleButton").AsButton().Invoke();
        var target = Retry.WhileNull(() => session.FindAllAny("DllTargetCheckBox").FirstOrDefault(c => c.AsCheckBox().ToggleState == ToggleState.On)
                                ?? session.FindAllAny("DllTargetCheckBox").FirstOrDefault(c => c.Name.Contains(ModFlows.ModName, StringComparison.OrdinalIgnoreCase)),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-dll-targets.txt", session.DumpAll());
        Assert.True(target != null, "no checked install target for the added DLL (see uia-dll-targets.txt)");
        target!.AsCheckBox().Toggle();
        session.WaitForAny("DllApplyTargetsButton").AsButton().Invoke();
        Retry.WhileNull(() => session.FindAllAny("InlineDialogPrimaryButton").FirstOrDefault() ?? session.FindAllAny("ConfirmButton").FirstOrDefault(),
            TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result?.AsButton().Invoke();

        var removed = Retry.WhileFalse(() => !File.Exists(added!), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-dll-uninstall.txt", session.DumpAll());
        Assert.True(removed, $"{added} still in the instance after uninstall (see uia-after-dll-uninstall.txt)");
        Assert.Equal(modFiles, ModFlows.PluginFiles(instanceDir));
    }
}
