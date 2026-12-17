using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public sealed class RenameInstanceWiringTests
{
    [Fact]
    public void RenameRefreshesAndReportsPartialResults()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.ModInstances.cs"));
        var start = source.IndexOf("private async Task RenameSelectedPackInstanceAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task ApplySelectedPackTouConfigAsync()", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = source[start..end];
        var rename = method.IndexOf("var result = await App.GetService<ModInstanceInstaller>()", StringComparison.Ordinal);
        var refresh = method.IndexOf("await RefreshPackInstancesAsync();", StringComparison.Ordinal);
        var finallyBlock = method.IndexOf("finally", StringComparison.Ordinal);
        var warning = method.IndexOf("UI.Packs.RenamePartial", StringComparison.Ordinal);
        Assert.True(rename >= 0 && rename < refresh && refresh < finallyBlock && finallyBlock < warning);
        Assert.Contains("result.MapStatus is ModInstanceInstaller.RenameMapStatus.Missing or ModInstanceInstaller.RenameMapStatus.Failed", method);
        Assert.Contains("catch (Exception ex)", method);
        Assert.Contains("ShowErrorDialogAsync(_localizationService.Get(\"Errors.OperationFailed\")", method);
    }

    [Fact]
    public void PartialMessageExistsInBothLanguagesWithMatchingPlaceholders()
    {
        string Message(string locale)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Localization", locale + ".json")));
            return json.RootElement.GetProperty("UI").GetProperty("Packs").GetProperty("RenamePartial").GetString()!;
        }

        var pl = Message("pl");
        var en = Message("en");
        Assert.False(string.IsNullOrWhiteSpace(pl));
        Assert.False(string.IsNullOrWhiteSpace(en));
        Assert.Equal(Regex.Matches(pl, @"\{[^{}]+\}").Select(m => m.Value).OrderBy(x => x),
            Regex.Matches(en, @"\{[^{}]+\}").Select(m => m.Value).OrderBy(x => x));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
