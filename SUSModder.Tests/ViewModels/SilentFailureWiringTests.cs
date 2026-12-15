using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public sealed class SilentFailureWiringTests
{
    [Fact]
    public void UninstallAndBulkOperationsReportFailures()
    {
        var root = RepoRoot();
        var uninstall = File.ReadAllText(Path.Combine(root, "SUSModder", "ViewModels", "MainWindowViewModel.ModOperations.cs"));
        uninstall = uninstall[uninstall.IndexOf("#region Uninstall", StringComparison.Ordinal)..];
        Assert.Contains("GetFormatted(\"ModOperations.UninstallFailed\"", uninstall);
        Assert.Contains("await ShowErrorDialogAsync(", uninstall);
        var bulk = File.ReadAllText(Path.Combine(root, "SUSModder", "ViewModels", "MainWindowViewModel.BulkOperations.cs"));
        Assert.Contains("var results = await RunBulkQueueAsync(", bulk);
        Assert.Contains("results.Where(r => !r.Success).Select(r => r.ModName)", bulk);
        Assert.Equal(2, Regex.Matches(bulk, "var failed = await RunPackBulkQueueAsync").Count);
        Assert.Contains("await processAsync(pack, CancellationToken.None)", bulk);
        Assert.Contains("ShowBulkFailuresAsync(failed, \"UI.Bulk.Packs.DeleteFailed\"", bulk);
        Assert.Contains("ShowBulkFailuresAsync(failed, \"UI.Bulk.Packs.UpdateFailed\"", bulk);
    }

    // SUS-49 C7: zbiorcza aktualizacja przy niedostępnym katalogu mówi to samo co „Sprawdź aktualizacje".
    [Fact]
    public void BulkUpdateReportsCatalogFailureLikeTheInteractiveCheck()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.BulkOperations.cs"));
        var start = source.IndexOf("private async Task BulkUpdateSelectedAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("var updatesByName", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var guard = source[start..end];
        // Review #107: niedostępny katalog (HTTP 503) to Success=true z pustą listą; sygnał CatalogUnavailable z Core.
        Assert.Matches(@"if \(!check\.Success \|\| check\.CatalogUnavailable\)\s*\{(\s*//[^\n]*)*\s*await ShowErrorDialogAsync\(", guard);
        Assert.Contains("_localizationService.Get(\"Updates.CheckFailedWithoutDetails\")", guard);
        Assert.Contains("_localizationService.GetFormatted(\"Updates.CheckFailed\", check.ErrorMessage", guard);
        var interactive = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.Updates.cs"));
        Assert.Contains("GetFormatted(\"Updates.CheckFailed\", result.ErrorMessage", interactive);
    }

    [Fact]
    public void PackQueueRecordsExceptionsAndSkipsMissingUpdates()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.BulkOperations.cs"));
        var updateStart = source.IndexOf("private async Task BulkUpdateSelectedPacksAsync()", StringComparison.Ordinal);
        var updateEnd = source.IndexOf("private async Task BulkDeleteSelectedPacksAsync()", updateStart, StringComparison.Ordinal);
        Assert.True(updateStart >= 0 && updateEnd > updateStart);
        var update = source[updateStart..updateEnd];
        Assert.Matches(@"if\s*\(instance == null\)\s*return true;", update);
        Assert.Matches(@"if\s*\(updatedMod == null\)\s*return true;", update);
        var queueStart = source.IndexOf("private async Task<IReadOnlyList<string>> RunPackBulkQueueAsync(", StringComparison.Ordinal);
        var queueEnd = source.IndexOf("private async Task<IReadOnlyList<ModInstallQueueItemResult>> RunBulkQueueAsync(", queueStart, StringComparison.Ordinal);
        Assert.True(queueStart >= 0 && queueEnd > queueStart);
        // SUS-49: wyjątek z pozycji zamienia OperationRunner na Failed (OperationRunnerTests), więc każdy wynik
        // inny niż sukces (porażka, wyjątek, zestaw zajęty) trafia na listę.
        Assert.Contains("await Operations.RunAsync(new PackOperationTarget(pack)", source[queueStart..queueEnd]);
        Assert.Matches(@"if \(outcome != OperationOutcome\.Succeeded\)\s*failed\.Add\(pack\.DisplayName\);", source[queueStart..queueEnd]);
    }

    [Fact]
    public void StartupReportsBeforeClosingSplash()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "App.axaml.cs"));
        var start = source.IndexOf("string? logPath = null;", StringComparison.Ordinal);
        var message = source.IndexOf("MessageBoxW(IntPtr.Zero, message", start, StringComparison.Ordinal);
        var close = source.IndexOf("_splashWindow?.Close();", message, StringComparison.Ordinal);
        Assert.True(start >= 0 && message > start && close > message);
        Assert.Contains("File.AppendAllText(path", source);
        Assert.Contains("Errors.StartupFailedNoLog", source);
        Assert.Matches(@"mainWindow\.Show\(\);\s*mainWindowShown = true;", source);
        Assert.Matches(@"if\s*\(!mainWindowShown\)\s*\{\s*_splashWindow\?\.Close\(\);\s*desktop\.Shutdown\(\);", source);
        Assert.Contains("Errors.StartupPartialWithLog", source);
        Assert.Contains("Errors.StartupPartialNoLog", source);
    }

    [Theory]
    [InlineData("ModOperations.UninstallFailed")]
    [InlineData("UI.Bulk.UninstallFailed")]
    [InlineData("UI.Bulk.Packs.DeleteFailed")]
    [InlineData("UI.Bulk.Packs.UpdateFailed")]
    [InlineData("UI.Bulk.Packs.UpdateSelectedTitle")]
    [InlineData("Errors.StartupFailedWithLog")]
    [InlineData("Errors.StartupFailedNoLog")]
    [InlineData("Errors.StartupPartialWithLog")]
    [InlineData("Errors.StartupPartialNoLog")]
    [InlineData("Dialogs.Error.Title")]
    public void NewMessagesHaveMatchingPlaceholders(string key)
    {
        string Message(string locale)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Localization", locale + ".json")));
            var value = json.RootElement;
            foreach (var part in key.Split('.')) value = value.GetProperty(part);
            return value.GetString()!;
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
