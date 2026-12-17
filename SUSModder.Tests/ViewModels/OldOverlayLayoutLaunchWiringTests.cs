using System;
using System.IO;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// MainWindowViewModel nie jest konstruowalny w testach (ciężkie DI/Avalonia), więc kolejność
/// „najpierw decyzja, potem zapisy i start" sprawdzamy na źródle (wzorzec: PackTouConfigSaveWiringTests).
/// Samo decyzje behawioralnie testuje OldOverlayLayoutCheckTests.
/// </summary>
public sealed class OldOverlayLayoutLaunchWiringTests
{
    private static string Source() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.GameLaunch.cs"));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Brak metody {signature}");
        var next = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    [Fact]
    public void LaunchValidatesAndDecidesBeforeTouchingAnything()
    {
        var launch = Method(Source(), "internal async Task LaunchModItemAsync");

        // Decyzja użytkownika jest w ścieżce uruchomienia i zapada po walidacjach ścieżki moda.
        Assert.Contains("OldOverlayLayoutCheck.GuardLaunchAsync(", launch);
        Assert.Contains("ConfirmLaunchWithOldModLayoutAsync,", launch);

        // Ani jeden zapis ani start nie może wyprzedzić decyzji.
        Assert.DoesNotContain("ShowProgress = true", launch);
        Assert.DoesNotContain("HandleSUStatsChoice", launch);
        Assert.DoesNotContain("CreateApiSetFileIfNeeded", launch);
        Assert.DoesNotContain("RemoveApiSetFileIfExists", launch);
        Assert.DoesNotContain("LaunchSteamGameAsync", launch);
        Assert.DoesNotContain("LaunchEpicGameAsync", launch);
    }

    [Fact]
    public void WritesAndGameStartLiveOnlyBehindTheDecision()
    {
        var source = Source();
        var continueLaunch = Method(source, "private async Task ContinueLaunchAsync");

        // Karta „busy" (ShowProgress + IsInstalling) ustawia runner przed decyzją i startem gry (SUS-49).
        Assert.Contains("new ModItemOperationTarget(currentSelectedMod)", continueLaunch);
        Assert.Contains("HandleSUStatsChoice(modConfig)", continueLaunch);
        Assert.Contains("CreateApiSetFileIfNeeded(modConfig)", continueLaunch);
        Assert.Contains("LaunchSteamGameAsync(currentSelectedMod, modConfig)", continueLaunch);
        Assert.Contains("LaunchEpicGameAsync(currentSelectedMod, modConfig)", continueLaunch);

        // Ta metoda jest wywołana dokładnie jeden raz — jako „proceed" w GuardLaunchAsync.
        Assert.Equal(2, Count(source, "ContinueLaunchAsync("));
    }

    [Fact]
    public void CancellingSUStatsChoiceDoesNotDeleteApiSet()
    {
        var continueLaunch = Method(Source(), "private async Task ContinueLaunchAsync");

        var cancelCheck = continueLaunch.IndexOf("statsChoice == null", StringComparison.Ordinal);
        var firstRemove = continueLaunch.IndexOf("RemoveApiSetFileIfExists", StringComparison.Ordinal);
        Assert.True(cancelCheck >= 0 && firstRemove > cancelCheck,
            "Usuwanie ApiSet.ini musi następować po obsłudze anulowania.");
    }

    [Fact]
    public void DialogUsesTheLocalizedWarningAndBothButtons()
    {
        var confirm = Method(Source(), "private Task<bool> ConfirmLaunchWithOldModLayoutAsync");

        Assert.Contains("ShowConfirmDialogAsync(", confirm);
        Assert.Contains("warning.Message", confirm);
        Assert.Contains("warning.Title", confirm);
        Assert.Contains("warning.LaunchWithoutMod", confirm);
        Assert.Contains("warning.ReinstallFirst", confirm);
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
