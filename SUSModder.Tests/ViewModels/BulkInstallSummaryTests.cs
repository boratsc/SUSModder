using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using SUSModder.ViewModels;
using SUSModder.ViewModels.Helpers;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;

namespace SUSModder.Tests.ViewModels;

public class BulkInstallSummaryTests
{
    private static readonly string[] SummaryKeys =
    {
        "UI.Bulk.InstallSummaryTitle", "UI.Bulk.InstallSummaryOne", "UI.Bulk.InstallSummaryFew",
        "UI.Bulk.InstallSummaryMany", "UI.Bulk.Installed", "UI.Bulk.InstallUnconfirmed",
        "UI.Bulk.InstallUnconfirmedHint"
    };

    private static ModInstallQueueItemResult R(string name, bool success, string? error = null) =>
        new() { ModName = name, Success = success, ErrorMessage = error };

    [Fact]
    public void AllTrue_ReportsInstalledNamesAndCounts()
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("pl");
        var message = BulkInstallSummaryRenderer.Build(new[] { R("Gra A", true), R("Gra B", true) }, loc);

        Assert.Equal("Podsumowanie instalacji", message.Title);
        Assert.Contains("Po instalacji 2 modów: zainstalowano 2, nie potwierdzono 0", message.Text);
        Assert.Contains("Zainstalowano (2): Gra A, Gra B", message.Text);
        Assert.DoesNotContain("Nie potwierdzono instalacji", message.Text);
        Assert.DoesNotContain("1. Znajdź", message.Text);
    }

    [Fact]
    public void Mixed_ReportsBothGroupsInEnglishAndIgnoresRawErrors()
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("en");
        var message = BulkInstallSummaryRenderer.Build(new[]
        {
            R("Alpha", true, "raw success detail"), R("Beta", false, "boom: C:\\secret")
        }, loc);

        Assert.Equal("Installation summary", message.Title);
        Assert.Contains("After installing 2 mods: 1 installed, 1 not confirmed", message.Text);
        Assert.Contains("Installed (1): Alpha", message.Text);
        Assert.Contains("Installation not confirmed (1): Beta", message.Text);
        Assert.Contains("1. Find the mod in the list. 2. Check its details. 3. See what you can do next.", message.Text);
        Assert.DoesNotContain("boom", message.Text);
        Assert.DoesNotContain("raw success detail", message.Text);
        Assert.DoesNotContain("C:\\secret", message.Text);
        Assert.DoesNotContain("Click \"Install\"", message.Text);
    }

    [Fact]
    public void AllFalse_ShowsOnlyUnconfirmedGroupWithDetailsCheck()
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("pl");
        var message = BulkInstallSummaryRenderer.Build(new[]
        {
            R("X", false, "detail X"), R("Y", false, "detail Y")
        }, loc);

        Assert.Contains("Po instalacji 2 modów: zainstalowano 0, nie potwierdzono 2", message.Text);
        Assert.DoesNotContain("Zainstalowano (", message.Text);
        Assert.Contains("Nie potwierdzono instalacji (2): X, Y", message.Text);
        Assert.Contains("1. Znajdź moda na liście. 2. Sprawdź informacje o nim. 3. Zobacz, co możesz zrobić.", message.Text);
        Assert.DoesNotContain("Zainstaluj", message.Text);
        Assert.DoesNotContain("jeszcze raz", message.Text);
        Assert.DoesNotContain("detail X", message.Text);
        Assert.DoesNotContain("detail Y", message.Text);
    }

    [Fact]
    public void EmptyResults_ProduceZeroSummaryWithoutGroupsInBothLanguages()
    {
        var pl = new LocalizationService();
        pl.ChangeCulture("pl");
        var en = new LocalizationService();
        en.ChangeCulture("en");

        var polish = BulkInstallSummaryRenderer.Build(Array.Empty<ModInstallQueueItemResult>(), pl);
        var english = BulkInstallSummaryRenderer.Build(Array.Empty<ModInstallQueueItemResult>(), en);

        Assert.Contains("Po instalacji 0 modów: zainstalowano 0, nie potwierdzono 0", polish.Text);
        Assert.Contains("After installing 0 mods: 0 installed, 0 not confirmed", english.Text);
        foreach (var text in new[] { polish.Text, english.Text })
        {
            Assert.DoesNotContain("Zainstalowano (", text);
            Assert.DoesNotContain("Installed (", text);
            Assert.DoesNotContain("Nie potwierdzono instalacji (", text);
            Assert.DoesNotContain("Installation not confirmed (", text);
            Assert.DoesNotContain("1. Znajdź", text);
            Assert.DoesNotContain("1. Find", text);
        }
    }

    [Theory]
    [InlineData(1, "Po instalacji 1 modu: zainstalowano 1, nie potwierdzono 0", "After installing 1 mod: 1 installed, 0 not confirmed")]
    [InlineData(2, "Po instalacji 2 modów: zainstalowano 2, nie potwierdzono 0", "After installing 2 mods: 2 installed, 0 not confirmed")]
    [InlineData(5, "Po instalacji 5 modów: zainstalowano 5, nie potwierdzono 0", "After installing 5 mods: 5 installed, 0 not confirmed")]
    [InlineData(12, "Po instalacji 12 modów: zainstalowano 12, nie potwierdzono 0", "After installing 12 mods: 12 installed, 0 not confirmed")]
    [InlineData(22, "Po instalacji 22 modów: zainstalowano 22, nie potwierdzono 0", "After installing 22 mods: 22 installed, 0 not confirmed")]
    [InlineData(101, "Po instalacji 101 modów: zainstalowano 101, nie potwierdzono 0", "After installing 101 mods: 101 installed, 0 not confirmed")]
    public void Counts_UsePolishAndEnglishPluralForms(int count, string expectedPl, string expectedEn)
    {
        var results = Enumerable.Range(0, count).Select(i => R($"Mod {i}", true)).ToArray();

        var pl = new LocalizationService();
        pl.ChangeCulture("pl");
        Assert.Contains(expectedPl, BulkInstallSummaryRenderer.Build(results, pl).Text);

        var en = new LocalizationService();
        en.ChangeCulture("en");
        Assert.Contains(expectedEn, BulkInstallSummaryRenderer.Build(results, en).Text);
    }

    [Fact]
    public void SummaryKeys_HaveMatchingPlaceholdersInPlAndEn()
    {
        var pl = Read("pl", _ => false, "bulk install summary");
        var en = Read("en", _ => false, "bulk install summary");

        foreach (var key in SummaryKeys)
        {
            Assert.True(pl.TryGetValue(key, out var polish), key);
            Assert.True(en.TryGetValue(key, out var english), key);
            Assert.Equal(Placeholders(polish!), Placeholders(english!));
        }
    }
}

/// <summary>Testy zachowania koordynacji kolejki i podsumowania bez instalacji, gry i sieci.</summary>
public sealed class BulkInstallSummaryFlowTests
{
    private static ModInstallQueueItemResult R(string name, bool success, string? error = null) =>
        new() { ModName = name, Success = success, ErrorMessage = error };

    [Fact]
    public async Task Summary_IsShownAfterQueueAndKeepsLastFailurePanel()
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("pl");
        var panel = new FakeFailurePanel(loc);
        var events = new List<string>();
        string? shownTitle = null;
        string? shownMessage = null;
        var queueDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<IReadOnlyList<ModInstallQueueItemResult>> QueueAsync()
        {
            events.Add("queue:start");
            // Panel otwarty przed podsumowaniem (np. z wcześniejszej pojedynczej instalacji): flow go nie dotyka.
            // Sama kolejka od SUS-49 (C6) nie otwiera już panelu dla nieudanych pozycji.
            panel.Show("Mod A", "BOOM-SECRET-XYZ at C:\\secret");
            events.Add("queue:done");
            queueDone.SetResult();
            return Task.FromResult<IReadOnlyList<ModInstallQueueItemResult>>(
                new[] { R("Mod A", false, "BOOM-SECRET-XYZ at C:\\secret") });
        }

        async Task ShowAsync(string title, string message)
        {
            Assert.True(queueDone.Task.IsCompleted, "Podsumowanie nie może pojawić się przed końcem kolejki.");
            events.Add("summary:open");
            shownTitle = title;
            shownMessage = message;
            var before = panel.ViewModel;
            Assert.True(panel.Visible);
            await Task.Yield();
            Assert.True(panel.Visible);
            Assert.Same(before, panel.ViewModel);
            events.Add("summary:closed");
        }

        await BulkInstallSummaryFlow.RunAsync(QueueAsync, loc, ShowAsync);

        Assert.Equal(new[] { "queue:start", "queue:done", "summary:open", "summary:closed" }, events);
        Assert.Equal("Podsumowanie instalacji", shownTitle);
        Assert.Contains("Po instalacji 1 modu: zainstalowano 0, nie potwierdzono 1", shownMessage);
        Assert.Contains("Nie potwierdzono instalacji (1): Mod A", shownMessage);
        Assert.Contains("1. Znajdź moda na liście.", shownMessage);
        Assert.DoesNotContain("BOOM-SECRET-XYZ", shownMessage!);
        Assert.DoesNotContain("C:\\secret", shownMessage!);
        Assert.True(panel.Visible);
    }

    [Fact]
    public async Task EarlierFailureThenSuccess_IsAccountedForWithoutShowingFailurePanel()
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("en");
        var panel = new FakeFailurePanel(loc);
        var events = new List<string>();
        string? shownMessage = null;

        Task<IReadOnlyList<ModInstallQueueItemResult>> QueueAsync()
        {
            events.Add("first:start");
            panel.Show("Alpha", "boom");
            events.Add("first:failed");
            // Kolejna operacja czyści stary panel (ModOperations.cs:99-110), więc sukces go nie wznawia.
            events.Add("second:start");
            panel.Clear();
            events.Add("second:succeeded");
            return Task.FromResult<IReadOnlyList<ModInstallQueueItemResult>>(new[]
            {
                R("Alpha", false, "boom"), R("Beta", true, "raw success detail")
            });
        }

        async Task ShowAsync(string _, string message)
        {
            events.Add("summary:open");
            shownMessage = message;
            Assert.False(panel.Visible);
            Assert.Null(panel.ViewModel);
            await Task.Yield();
            Assert.False(panel.Visible);
            Assert.Null(panel.ViewModel);
            events.Add("summary:closed");
        }

        await BulkInstallSummaryFlow.RunAsync(QueueAsync, loc, ShowAsync);

        Assert.Equal(new[]
        {
            "first:start", "first:failed", "second:start", "second:succeeded",
            "summary:open", "summary:closed"
        }, events);
        Assert.Contains("After installing 2 mods: 1 installed, 1 not confirmed", shownMessage);
        Assert.Contains("Installed (1): Beta", shownMessage);
        Assert.Contains("Installation not confirmed (1): Alpha", shownMessage);
        Assert.Contains("1. Find the mod in the list.", shownMessage);
        Assert.DoesNotContain("boom", shownMessage!);
        Assert.DoesNotContain("raw success detail", shownMessage!);
        Assert.False(panel.Visible);
    }

    [Fact]
    public async Task EmptyQueue_DoesNotOpenSummaryDialog()
    {
        var called = false;
        await BulkInstallSummaryFlow.RunAsync(
            () => Task.FromResult<IReadOnlyList<ModInstallQueueItemResult>>(Array.Empty<ModInstallQueueItemResult>()),
            new LocalizationService(),
            (_, _) =>
            {
                called = true;
                return Task.CompletedTask;
            });

        Assert.False(called);
    }

    [Fact]
    public async Task RealQueueCancellationFromProcessor_PropagatesWithoutSummary()
    {
        using var cts = new CancellationTokenSource();
        var loc = new LocalizationService();
        loc.ChangeCulture("pl");
        var items = Enumerable.Range(1, 2)
            .Select(id => new ModQueueItem { ModId = id, ModName = $"Mod {id}", Operation = ModQueueOperation.Install })
            .ToArray();
        var processed = new List<int>();
        var showCalled = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BulkInstallSummaryFlow.RunAsync(
            () => new ModInstallQueue().RunAsync(items, (item, token) =>
            {
                processed.Add(item.ModId);
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(R(item.ModName, true));
            }, cancellationToken: cts.Token),
            loc,
            (_, _) =>
            {
                showCalled = true;
                return Task.CompletedTask;
            }));

        Assert.Equal(new[] { 1 }, processed);
        Assert.False(showCalled);
    }

    [Fact]
    public async Task RealQueueProcessorException_IsUnconfirmedResultWithoutLeakingDetails()
    {
        const string secret = "SECRET-C:\\private";
        var loc = new LocalizationService();
        loc.ChangeCulture("en");
        var items = new[] { new ModQueueItem { ModId = 1, ModName = "Alpha", Operation = ModQueueOperation.Install } };
        IReadOnlyList<ModInstallQueueItemResult>? results = null;
        string? shown = null;

        await BulkInstallSummaryFlow.RunAsync(
            async () => results = await new ModInstallQueue().RunAsync(items, (_, _) =>
                throw new InvalidOperationException(secret)),
            loc,
            (title, text) =>
            {
                Assert.Equal("Installation summary", title);
                shown = text;
                return Task.CompletedTask;
            });

        Assert.False(results![0].Success);
        Assert.Equal(secret, results[0].ErrorMessage);
        Assert.Contains("After installing 1 mod: 0 installed, 1 not confirmed", shown);
        Assert.Contains("Installation not confirmed (1): Alpha", shown);
        Assert.Contains("1. Find the mod in the list.", shown);
        Assert.DoesNotContain(secret, shown!);
        Assert.DoesNotContain("Installed (", shown!);
    }

    private sealed class FakeFailurePanel
    {
        private readonly ILocalizationService _loc;

        public FakeFailurePanel(ILocalizationService loc) => _loc = loc;

        public bool Visible { get; private set; }
        public PostInstallFailureViewModel? ViewModel { get; private set; }

        public void Show(string modName, string rawError)
        {
            Visible = true;
            ViewModel = new PostInstallFailureViewModel(modName, rawError, "log", _loc);
        }

        public void Clear()
        {
            Visible = false;
            ViewModel = null;
        }
    }
}

public class BulkInstallSummaryWiringTests
{
    [Fact]
    public void BulkInstall_UsesSummaryFlowAndDoesNotTouchFailurePanels()
    {
        var root = RepoRoot();
        var source = File.ReadAllText(Path.Combine(root, "SUSModder", "ViewModels", "MainWindowViewModel.BulkOperations.cs"));
        var start = source.IndexOf("private async Task BulkInstallSelectedAsync()", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task BulkUpdateSelectedAsync()", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var install = source[start..end].Replace("\r\n", "\n");

        var gate = install.IndexOf("if (!proceed)", StringComparison.Ordinal);
        var flow = install.IndexOf("await BulkInstallSummaryFlow.RunAsync(", StringComparison.Ordinal);
        Assert.True(gate >= 0 && flow > gate);
        Assert.Contains("_localizationService,\n                ShowMessageAsync);", install);
        Assert.DoesNotContain("catch (", install);
        Assert.DoesNotContain("OperationCanceledException", install);
        var tail = install[install.IndexOf("_localizationService,", flow, StringComparison.Ordinal)..];
        Assert.DoesNotContain("ErrorMessage", tail);
        Assert.DoesNotContain("IsPostInstallFailureVisible", install);
        Assert.DoesNotContain("PostInstallFailureViewModel", install);

        var helper = File.ReadAllText(Path.Combine(root, "SUSModder", "ViewModels", "Helpers", "BulkInstallSummaryRenderer.cs"));
        Assert.DoesNotContain("ErrorMessage", helper);
        Assert.DoesNotContain("catch (", helper);
        Assert.Matches(@"await runQueueAsync\(\)\.ConfigureAwait\(false\);[\s\S]*await showMessageAsync", helper);
    }

    [Fact]
    public void InlineDialogCode_DoesNotReferencePostInstallPanels()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.Dialogs.cs"))
            .Replace("\r\n", "\n");
        var inline = Slice(source, "private async Task<InlineDialogResult> ShowInlineDialogAsync(",
            "private async Task ShowMessageAsync(");
        var message = Slice(source, "private async Task ShowMessageAsync(", "private Task ShowErrorDialogAsync(");

        foreach (var body in new[] { inline, message })
        {
            Assert.DoesNotContain("IsPostInstallFailureVisible", body);
            Assert.DoesNotContain("PostInstallFailureViewModel", body);
            Assert.DoesNotContain("IsPostInstallSuccessVisible", body);
            Assert.DoesNotContain("PostInstallSuccessViewModel", body);
            Assert.DoesNotContain("IsLaunchDiagnosticsVisible", body);
        }
    }

    private static string Slice(string source, string from, string to)
    {
        var start = source.IndexOf(from, StringComparison.Ordinal);
        var end = source.IndexOf(to, start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return source[start..end];
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
