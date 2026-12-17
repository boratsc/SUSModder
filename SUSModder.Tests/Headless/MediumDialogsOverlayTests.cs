using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-50 (partia 3): okna z listami i viewmodelami przeniesione na ModalDialog. Zachowanie w nakładce okna głównego
/// (tam pokazuje je aplikacja): wyniki, Enter/Escape, zamykanie przez viewmodel, listy i przewijana treść.
/// </summary>
public sealed class MediumDialogsOverlayTests : HeadlessViewTestBase
{
    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressKey(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static Window Owner()
    {
        var owner = new Window { Width = 1270, Height = 960, Content = new Grid { Children = { new ModalOverlayHost() } } };
        owner.Show();
        return owner;
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    // W nakładce treść dialogu jest w karcie okna głównego.
    private static IEnumerable<T> InOwner<T>(Window owner) where T : Control => owner.GetLogicalDescendants().OfType<T>();

    // ---------- EpicErrorDialog ----------

    [AvaloniaFact]
    public async Task EpicError_InOverlay_CopyKeepsOpen_CloseAndEscapeClose()
    {
        var owner = Owner();
        var dialog = new EpicErrorDialog("Town of Us", "linia 1\nlinia 2");
        var vm = (EpicErrorDialogViewModel)dialog.DataContext!;
        var shown = dialog.ShowDialog(owner);
        Assert.True(dialog.IsInOverlay);

        Assert.Equal("linia 1\nlinia 2", Find<TextBox>(dialog, "LogTextBox").Text);
        var instruction = InOwner<TextBlock>(owner).Single(t => t.Classes.Contains("instruction-text"));
        Assert.Contains(instruction.Inlines!.OfType<Avalonia.Controls.Documents.Run>(), r => r.Text == "Town of Us");
        // W nakładce przyciski są w karcie okna głównego; Command wskazuje komendę viewmodelu.
        Press(ButtonFor(owner, vm.CopyLogCommand));
        Assert.True(dialog.IsOpen);

        Press(ButtonFor(owner, vm.CloseCommand));
        await shown;
        Assert.False(dialog.IsOpen);

        var escape = new EpicErrorDialog("A", "log");
        shown = escape.ShowDialog(owner);
        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(escape.IsOpen);
    }

    [AvaloniaFact]
    public void EpicError_LogFillsCardAndScrolls_WindowStaysResizable()
    {
        var owner = Owner();
        var dialog = new EpicErrorDialog("A", string.Join("\n", Enumerable.Range(1, 200).Select(i => $"linia {i}")));
        _ = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();

        var log = Find<TextBox>(dialog, "LogTextBox");
        var scroll = log.GetLogicalAncestors().OfType<ScrollViewer>().First();
        Assert.True(scroll.Bounds.Height > 150, $"wysokość logu {scroll.Bounds.Height}");
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height, "długi log się przewija");

        var window = new EpicErrorDialog("A", "log");
        Assert.True(window.CanResize);
        Assert.Equal(640, window.MinWidth);
        Assert.Equal(480, window.MinHeight);
    }

    // ---------- ModChangelogDialog ----------

    [AvaloniaFact]
    public async Task ModChangelog_LoadsEntriesOnOpen_EscapeCloses()
    {
        var owner = Owner();
        var vm = DialogSamples.Changelog("en");
        var dialog = new ModChangelogDialog(vm);
        var shown = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ModChangelogState.Success, vm.State);
        Assert.Equal(2, InOwner<Border>(owner).Count(b => b.Classes.Contains("changelog-section")));
        Assert.Contains(InOwner<TextBlock>(owner), t => t.Text == "5.2.0" && t.IsEffectivelyVisible);
        Assert.Contains(InOwner<TextBlock>(owner), t => t.Text == "ModChangelog.FallbackLanguageNotice" && t.IsEffectivelyVisible);
        Assert.Contains(InOwner<Button>(owner), b => Equals(b.Content, "ModChangelog.OpenRelease"));

        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(dialog.IsOpen);
    }

    [AvaloniaFact]
    public async Task ModChangelog_ViewModelCloseCommandClosesOverlay()
    {
        var owner = Owner();
        var vm = DialogSamples.Changelog();
        var dialog = new ModChangelogDialog(vm);
        var shown = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(InOwner<TextBlock>(owner), t => t.Text == "ModChangelog.FallbackLanguageNotice" && t.IsEffectivelyVisible);

        vm.CloseCommand.Execute().Subscribe();
        await shown;
        Assert.False(dialog.IsOpen);
    }

    // ---------- FirewallModSelectionDialog ----------

    [AvaloniaFact]
    public async Task Firewall_InOverlay_ConfirmReturnsSelection_EscapeReturnsNull()
    {
        var owner = Owner();
        var b = new FirewallModItem { Name = "B", ExePath = @"C:\B\Among Us.exe" };
        var dialog = new FirewallModSelectionDialog(new[] { new FirewallModItem { Name = "A", ExePath = @"C:\A\Among Us.exe" }, b });
        var shown = dialog.ShowDialog(owner);
        var confirm = dialog.GetButton("ConfirmButton");
        Assert.False(confirm.IsEnabled);

        Find<ListBox>(dialog, "ModsListBox").SelectedIndex = 1;
        Assert.True(confirm.IsEnabled);
        Click(confirm);
        await shown;
        Assert.Same(b, dialog.SelectedMod);

        var cancel = new FirewallModSelectionDialog(new[] { b });
        shown = cancel.ShowDialog(owner);
        Find<ListBox>(cancel, "ModsListBox").SelectedIndex = 0;
        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.Null(cancel.SelectedMod);
    }

    // ---------- StorageOverviewDialog ----------

    [AvaloniaFact]
    public async Task Storage_EscapeCancelsMeasurementFirst_ThenCloses()
    {
        var owner = Owner();
        var backend = new DialogSamples.StorageBackend { Gate = new TaskCompletionSource() };
        using var vm = DialogSamples.Storage(backend);
        var dialog = new StorageOverviewDialog(vm);
        var shown = dialog.ShowDialog(owner);
        _ = vm.MeasureAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsMeasuring);

        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        Assert.True(backend.LastToken.IsCancellationRequested);
        Assert.True(dialog.IsOpen);

        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsMeasuring);
        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(dialog.IsOpen);
    }

    [AvaloniaFact]
    public async Task Storage_ShowsCategories_EnterAndCloseCommandClose()
    {
        var owner = Owner();
        using var vm = DialogSamples.Storage();
        var dialog = new StorageOverviewDialog(vm);
        var shown = dialog.ShowDialog(owner);
        await vm.MeasureAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Categories.Count);
        Assert.Contains(InOwner<TextBlock>(owner), t => t.Text == "UI.Storage.Category.ModInstallations");
        var buttons = InOwner<Button>(owner).ToList();
        Assert.Contains(buttons, b => ReferenceEquals(b.Command, vm.RefreshCommand) && b.IsEnabled);
        Assert.Contains(buttons, b => ReferenceEquals(b.Command, vm.CancelCommand) && !b.IsEffectivelyVisible);

        PressKey(owner, Key.Enter, PhysicalKey.Enter);
        await shown;
        Assert.False(dialog.IsOpen);

        var second = new StorageOverviewDialog(vm);
        shown = second.ShowDialog(owner);
        ((System.Windows.Input.ICommand)vm.CloseCommand).Execute(null);
        await shown;
        Assert.False(second.IsOpen);
    }

    // ---------- EnvironmentCheckReportDialog ----------

    [AvaloniaFact]
    public async Task EnvironmentReport_ShowsProblemsFirstAndRestCollapsed_EscapeCloses()
    {
        var owner = Owner();
        var dialog = new EnvironmentCheckReportDialog();
        dialog.ShowReport(DialogSamples.EnvironmentReport());
        var shown = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(dialog.Report);
        Assert.True(Find<TextBlock>(dialog, "SummaryText").IsEffectivelyVisible);
        Assert.False(Find<StackPanel>(dialog, "ProgressPanel").IsVisible);
        Assert.Equal(2, Find<ItemsControl>(dialog, "ResultsList").ItemCount);
        Assert.True(Find<Expander>(dialog, "RestExpander").IsVisible);
        Assert.True(Find<TextBlock>(dialog, "TimestampText").IsVisible);
        Assert.Equal(new[] { "RecheckButton", "CloseButton" },
            ((Panel)dialog.GetButton("CloseButton").Parent!).Children.OfType<Button>().Select(b => b.Name).ToArray());

        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(dialog.IsOpen);
    }

    // ---------- LoadServerConfigDialog ----------

    [AvaloniaFact]
    public async Task LoadServerConfig_SavedConfigsSelectFirst_LoadReturnsHash()
    {
        var owner = Owner();
        var dialog = new LoadServerConfigDialog(new[]
        {
            new SavedConfigItem { Hash = "AAA111", Date = "2026-12-01" },
            new SavedConfigItem { Hash = "BBB222", Date = "2026-11-01" }
        });
        var shown = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();
        owner.UpdateLayout();
        Assert.False(dialog.UseManualHash);
        Assert.True(dialog.GetButton("LoadButton").IsEnabled);
        Assert.Contains(InOwner<TextBlock>(owner), t => t.Text == "BBB222");
        // Pusty stan tylko bez zapisanych konfiguracji (dawny binding int -> BoolConverters.Not pokazywał go zawsze).
        Assert.DoesNotContain(InOwner<TextBlock>(owner), t => t.Text == "Tools.LoadServerConfig.NoSavedConfigs" && t.IsEffectivelyVisible);

        PressKey(owner, Key.Enter, PhysicalKey.Enter);
        await shown;
        Assert.True(dialog.DialogResult);
        Assert.Equal("AAA111", dialog.ResultHash);
    }

    [AvaloniaFact]
    public async Task LoadServerConfig_ManualModeNeedsCode_EscapeCancels()
    {
        var owner = Owner();
        var dialog = new LoadServerConfigDialog(Array.Empty<SavedConfigItem>());
        var shown = dialog.ShowDialog(owner);
        Assert.True(dialog.UseManualHash);
        Assert.False(dialog.GetButton("LoadButton").IsEnabled);

        dialog.ManualHash = "  KOD123  ";
        Assert.True(dialog.GetButton("LoadButton").IsEnabled);
        Find<RadioButton>(dialog, "SavedConfigRadio").IsChecked = true;
        Assert.False(dialog.UseManualHash);
        Assert.Contains(InOwner<TextBlock>(owner), t => t.Text == "Tools.LoadServerConfig.NoSavedConfigs" && t.IsEffectivelyVisible);
        Assert.False(dialog.GetButton("LoadButton").IsEnabled);
        Find<RadioButton>(dialog, "ManualHashRadio").IsChecked = true;
        Assert.True(dialog.UseManualHash);

        Click(dialog.GetButton("LoadButton"));
        await shown;
        Assert.Equal("KOD123", dialog.ResultHash);

        var cancel = new LoadServerConfigDialog(Array.Empty<SavedConfigItem>());
        shown = cancel.ShowDialog(owner);
        cancel.ManualHash = "X";
        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(cancel.DialogResult);
        Assert.Null(cancel.ResultHash);
    }

    // ---------- SteamQrAuthDialog ----------

    [AvaloniaFact]
    public async Task SteamQr_ViewModelResultClosesOverlay_CancelAndEscapeReturnFalse()
    {
        var owner = Owner();
        var vm = new SteamQrAuthDialogViewModel(DialogSamples.SteamContext()) { QrDisplay = DialogSamples.QrBlock() };
        var dialog = new SteamQrAuthDialog(vm);
        var shown = dialog.ShowDialog<bool>(owner);
        Assert.Equal(DialogSamples.QrBlock(), Find<TextBlock>(dialog, "QrText").Text);
        Assert.Equal(new[] { "FallbackButton", "CancelButton" },
            ((Panel)dialog.GetButton("CancelButton").Parent!).Children.OfType<Button>().Select(b => b.Name).ToArray());

        // Przyciski wykonują komendy viewmodelu (Command), więc „kliknięcie” = wykonanie komendy przycisku.
        Press(dialog.GetButton("CancelButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.False(await shown);
        Assert.False(vm.DialogResult);

        var escape = new SteamQrAuthDialog(new SteamQrAuthDialogViewModel(DialogSamples.SteamContext()));
        shown = escape.ShowDialog<bool>(owner);
        PressKey(owner, Key.Escape, PhysicalKey.Escape);
        Dispatcher.UIThread.RunJobs();
        Assert.False(await shown);

        var fallback = new SteamQrAuthDialog(new SteamQrAuthDialogViewModel(DialogSamples.SteamContext()));
        shown = fallback.ShowDialog<bool>(owner);
        Press(fallback.GetButton("FallbackButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.False(await shown);
        Assert.False(fallback.IsOpen);
    }

    // ---------- ChangePresetNamesDialog ----------

    [AvaloniaFact]
    public async Task ChangePresetNames_SaveRenamesShowsSummaryInOverlayAndCloses()
    {
        var dir = DialogSamples.PresetDirectory("Alfa", "Beta");
        try
        {
            var owner = Owner();
            var dialog = new ChangePresetNamesDialog(dir);
            var shown = dialog.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
            Assert.Equal(new[] { "Alfa", "Beta" }, dialog.PresetFiles.Select(f => f.OriginalName).ToArray());
            Assert.Equal(2, InOwner<TextBox>(owner).Count());
            Assert.DoesNotContain(InOwner<TextBlock>(owner), t => t.Text == "ChangePresetNames.NoFiles" && t.IsEffectivelyVisible);

            dialog.PresetFiles[0].NewName = "Gamma";
            Click(dialog.GetButton("ResetButton"));
            Assert.Equal("Alfa", dialog.PresetFiles[0].NewName);
            Assert.True(dialog.IsOpen);

            dialog.PresetFiles[1].NewName = "Delta";
            Click(dialog.GetButton("SaveButton"));
            Assert.True(File.Exists(Path.Combine(dir, "Delta.txt")));
            Assert.False(File.Exists(Path.Combine(dir, "Beta.txt")));

            // Podsumowanie jest dialogiem zagnieżdżonym w nakładce, nad listą.
            var summary = owner.GetLogicalDescendants().OfType<ModalOverlayHost>().Single().TopDialog;
            Assert.IsType<MessageDialog>(summary);
            Assert.Equal("ChangePresetNames.SuccessTitle", Find<TextBlock>(summary!, "TitleText").Text);
            PressKey(owner, Key.Enter, PhysicalKey.Enter);

            await shown;
            Assert.True(dialog.DialogResult);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public async Task ChangePresetNames_EscapeCancelsWithoutRenaming()
    {
        var dir = DialogSamples.PresetDirectory("Alfa");
        try
        {
            var owner = Owner();
            var dialog = new ChangePresetNamesDialog(dir);
            var shown = dialog.ShowDialog(owner);
            dialog.PresetFiles[0].NewName = "Inna";
            PressKey(owner, Key.Escape, PhysicalKey.Escape);
            await shown;
            Assert.False(dialog.DialogResult);
            Assert.True(File.Exists(Path.Combine(dir, "Alfa.txt")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
