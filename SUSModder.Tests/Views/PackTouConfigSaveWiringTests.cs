using System;
using System.IO;
using Xunit;

namespace SUSModder.Tests.Views;

/// <summary>
/// MainWindowViewModel nie jest konstruowalny w testach (ciężkie DI/Avalonia) — wiring opcji
/// „Zapisz bieżący config ToU" i jej odmowy w trakcie naprawy pilnujemy na źródle
/// (wzorzec: ModDetailFirewallRulesTests).
/// </summary>
public sealed class PackTouConfigSaveWiringTests
{
    [Fact]
    public void SaveMenuEntry_IsHiddenWhileThePackIsRepaired()
    {
        var axaml = Read("Views", "PackInstanceDetailDrawer.axaml");
        var start = axaml.IndexOf("UI.Packs.SaveTouConfig", StringComparison.Ordinal);
        Assert.True(start >= 0, "Brak pozycji UI.Packs.SaveTouConfig w menu drawera");
        var block = axaml[start..axaml.IndexOf("</MenuItem>", start, StringComparison.Ordinal)];

        Assert.Contains("IsVisible=\"{Binding CanSaveTouConfig}\"", block);
        Assert.Contains("DataContext.CapturePackTouConfigCommand}", block);
    }

    [Fact]
    public void CaptureHandler_RefusesWhenRepairOwnsThePack()
    {
        var vm = Read("ViewModels", "MainWindowViewModel.ModInstances.cs");
        var start = vm.IndexOf("private async Task CaptureSelectedPackTouConfigAsync", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var method = vm[start..vm.IndexOf("private async Task CapturePackTouConfigAsync", start, StringComparison.Ordinal)];

        // Ten sam warunek co widoczność menu — drugie kliknięcie po otwarciu menu też jest odrzucane.
        Assert.Contains("!pack.IsRepairPaused && !pack.IsRepairing && !pack.IsRepairActionRunning", method);
        Assert.Contains("await CapturePackTouConfigAsync(pack);", method);
        Assert.Contains("UI.Packs.Repair.PausedMessage", method);
        // Odmowa nie zapisuje snapshotu i nie zmienia zaznaczenia.
        Assert.DoesNotContain("TryCaptureGlobalToInstance", method);
        Assert.DoesNotContain("RefreshPackInstancesAsync", method);
    }

    private static string Read(string folder, string fileName) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", folder, fileName));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}