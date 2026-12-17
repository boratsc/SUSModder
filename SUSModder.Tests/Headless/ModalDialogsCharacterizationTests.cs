using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.Xaml.Interactivity;
using FluentIcons.Common;
using Microsoft.Extensions.Configuration;
using SUSModder.Behaviors;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Storage;
using SUSModder.Tests.Support;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-50: testy charakteryzujące okna dialogowe przed i po przejściu na wspólny ModalDialog.
/// Opisują zachowanie widoczne dla użytkownika (teksty, wynik każdego przycisku, Escape/Enter,
/// pomiar rozmiaru, wygląd okna: rozmiar, klasy przycisków i ikony, potrząsanie), a nie budowę drzewa,
/// więc mają przechodzić tak samo na starych oknach axaml i na nowych wrapperach.
/// </summary>
public sealed class ModalDialogsCharacterizationTests : HeadlessViewTestBase
{
    // ---------- pomocniki ----------

    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button ButtonByContent(Control root, string content) =>
        root.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, content));

    private static IEnumerable<string?> Texts(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text);

    private static Border IconBorder(Control root) =>
        root.GetLogicalDescendants().OfType<Border>().Single(b => b.Classes.Contains("modal-icon"));

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        // Bez KeyRelease: po Escape/Enter okno bywa już zamknięte (zwolniona platforma okna).
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void PressEscape(Window window) => Press(window, Key.Escape, PhysicalKey.Escape);

    private static void PressEnter(Window window) => Press(window, Key.Enter, PhysicalKey.Enter);

    /// <summary>Czeka (ograniczenie 5 s) na wynik pracy w tle, która wraca przez Dispatcher.</summary>
    private static void WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Krótko daje szansę pracy w tle, żeby udowodnić, że NIC się nie pojawiło.</summary>
    private static void Settle()
    {
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    private static (Window dialog, Func<bool> closed) Open(Window dialog)
    {
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        return (dialog, () => closed);
    }

    private static void AssertBorderlessChrome(Window dialog, double width, double height)
    {
        Assert.Equal(width, dialog.Width);
        Assert.Equal(height, dialog.Height);
        Assert.False(dialog.CanResize);
        Assert.Equal(WindowStartupLocation.CenterOwner, dialog.WindowStartupLocation);
        Assert.True(dialog.ExtendClientAreaToDecorationsHint);
        Assert.Contains(WindowTransparencyLevel.AcrylicBlur, dialog.TransparencyLevelHint);
    }

    private static void AssertButton(Button button, string cssClass, bool isDefault, bool isCancel, double? shake)
    {
        Assert.Contains(cssClass, button.Classes);
        Assert.Equal(isDefault, button.IsDefault);
        Assert.Equal(isCancel, button.IsCancel);
        var behavior = Interaction.GetBehaviors(button).OfType<ShakeOnLoadBehavior>().SingleOrDefault();
        if (shake is null)
        {
            Assert.Null(behavior);
            return;
        }

        Assert.NotNull(behavior);
        Assert.Equal(shake.Value, behavior!.Intensity);
        Assert.Equal(2, behavior.RepeatCount);
        Assert.Equal(TimeSpan.FromMilliseconds(600), behavior.Delay);
    }

    private static void AssertSymbolIcon(Control root, Symbol symbol, string? tone)
    {
        var border = IconBorder(root);
        var icon = Assert.IsType<FluentIcons.Avalonia.SymbolIcon>(border.Child);
        Assert.Equal(symbol, icon.Symbol);
        if (tone != null)
            Assert.Contains(tone, border.Classes);
        Assert.DoesNotContain(tone == "danger" ? "success" : "danger", border.Classes);
    }

    private static string TempDirWithBytes(int bytes)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sus50-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "sub", "a.bin"), new byte[bytes]);
        return dir;
    }

    // ---------- UninstallConfirmDialog ----------

    [AvaloniaFact]
    public void Uninstall_LooksAsBefore()
    {
        var dialog = new UninstallConfirmDialog("MojMod", "");
        dialog.Show();

        AssertBorderlessChrome(dialog, 480, 340);
        AssertSymbolIcon(dialog, Symbol.Delete, "danger");
        Assert.Equal("Dialogs.Uninstall.ConfirmButton", Find<Button>(dialog, "ConfirmButton").Content);
        Assert.Equal("Dialogs.Uninstall.CancelButton", Find<Button>(dialog, "CancelButton").Content);
        AssertButton(Find<Button>(dialog, "ConfirmButton"), "modal-danger", isDefault: false, isCancel: false, shake: 8);
        AssertButton(Find<Button>(dialog, "CancelButton"), "modal-secondary", isDefault: false, isCancel: true, shake: null);
        Assert.Equal(380, Find<TextBlock>(dialog, "MessageText").MaxWidth);
        Assert.False(Find<Border>(dialog, "SizeInfoBorder").IsVisible);
    }

    [AvaloniaFact]
    public void Uninstall_EscapeCancels()
    {
        var (dialog, closed) = Open(new UninstallConfirmDialog("MojMod", ""));

        PressEscape(dialog);

        Assert.True(closed());
        Assert.False(((UninstallConfirmDialog)dialog).Result);
    }

    [AvaloniaFact]
    public void Uninstall_EnterDoesNotConfirmWithoutDefaultButton()
    {
        var (dialog, closed) = Open(new UninstallConfirmDialog("MojMod", ""));

        PressEnter(dialog);

        Assert.False(closed());
        Assert.False(((UninstallConfirmDialog)dialog).Result);
    }

    [AvaloniaFact]
    public void Uninstall_ClosedWithoutChoiceIsNotConfirmed()
    {
        var (dialog, closed) = Open(new UninstallConfirmDialog("MojMod", ""));

        dialog.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed());
        Assert.False(((UninstallConfirmDialog)dialog).Result);
    }

    [AvaloniaFact]
    public void Uninstall_ShowsMeasuredDirectorySize()
    {
        var dir = TempDirWithBytes(2048);
        try
        {
            var dialog = new UninstallConfirmDialog("MojMod", dir);
            dialog.Show();
            var border = Find<Border>(dialog, "SizeInfoBorder");

            WaitUntil(() => border.IsVisible);

            Assert.True(border.IsVisible);
            Assert.Equal("Dialogs.Uninstall.SizeInfo|" + StorageSizeFormatter.Format(2048), Find<TextBlock>(dialog, "SizeInfoText").Text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void Uninstall_MissingDirectoryShowsNoSize()
    {
        var dialog = new UninstallConfirmDialog("MojMod", Path.Combine(Path.GetTempPath(), "sus50-brak-" + Guid.NewGuid().ToString("N")));
        dialog.Show();

        Settle();

        Assert.False(Find<Border>(dialog, "SizeInfoBorder").IsVisible);
    }

    // ---------- FactoryResetConfirmDialog ----------

    [AvaloniaFact]
    public void FactoryReset_LooksAsBefore()
    {
        var dialog = new FactoryResetConfirmDialog(Array.Empty<string>());
        dialog.Show();

        AssertBorderlessChrome(dialog, 500, 400);
        AssertSymbolIcon(dialog, Symbol.Warning, "danger");
        Assert.Equal("Tools.FactoryReset.WindowTitle", dialog.Title);
        Assert.Equal("Tools.FactoryReset.Message", Find<TextBlock>(dialog, "MessageText").Text);
        Assert.Equal(420, Find<TextBlock>(dialog, "MessageText").MaxWidth);
        Assert.Contains("Tools.FactoryReset.WarningMessage", Texts(dialog));
        Assert.Equal("Tools.FactoryReset.CancelButton", Find<Button>(dialog, "CancelButton").Content);
        AssertButton(Find<Button>(dialog, "ResetButton"), "modal-danger", isDefault: false, isCancel: false, shake: 6);
        AssertButton(Find<Button>(dialog, "CancelButton"), "modal-secondary", isDefault: false, isCancel: true, shake: null);
    }

    [AvaloniaFact]
    public void FactoryReset_EscapeCancels()
    {
        var (dialog, closed) = Open(new FactoryResetConfirmDialog(Array.Empty<string>()));

        PressEscape(dialog);

        Assert.True(closed());
        Assert.False(((FactoryResetConfirmDialog)dialog).Result);
    }

    [AvaloniaFact]
    public void FactoryReset_SumsDistinctExistingDirectoriesWithPolishPlural()
    {
        var a = TempDirWithBytes(1000);
        var b = TempDirWithBytes(500);
        try
        {
            var missing = Path.Combine(Path.GetTempPath(), "sus50-brak-" + Guid.NewGuid().ToString("N"));
            var dialog = new FactoryResetConfirmDialog(new[] { a, b, a, "", "  ", missing });
            dialog.Show();
            var border = Find<Border>(dialog, "SizeInfoBorder");

            WaitUntil(() => border.IsVisible);

            Assert.Equal(
                "Tools.FactoryReset.SizeInfo|" + StorageSizeFormatter.Format(1500) + ",2,Tools.FactoryReset.DirectoryPlural2",
                Find<TextBlock>(dialog, "SizeInfoText").Text);
        }
        finally
        {
            Directory.Delete(a, recursive: true);
            Directory.Delete(b, recursive: true);
        }
    }

    [AvaloniaFact]
    public void FactoryReset_SingleDirectoryUsesSingular()
    {
        var a = TempDirWithBytes(10);
        try
        {
            var dialog = new FactoryResetConfirmDialog(new[] { a });
            dialog.Show();
            var border = Find<Border>(dialog, "SizeInfoBorder");

            WaitUntil(() => border.IsVisible);

            Assert.EndsWith(",1,Tools.FactoryReset.DirectorySingular", Find<TextBlock>(dialog, "SizeInfoText").Text);
        }
        finally
        {
            Directory.Delete(a, recursive: true);
        }
    }

    [AvaloniaFact]
    public void FactoryReset_EmptyDirectoriesShowNoSize()
    {
        var empty = Path.Combine(Path.GetTempPath(), "sus50-pusty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);
        try
        {
            var dialog = new FactoryResetConfirmDialog(new[] { empty });
            dialog.Show();

            Settle();

            Assert.False(Find<Border>(dialog, "SizeInfoBorder").IsVisible);
        }
        finally
        {
            Directory.Delete(empty);
        }
    }

    // ---------- NoUpdateDialog ----------

    [AvaloniaFact]
    public void NoUpdate_LooksAsBefore()
    {
        var dialog = new NoUpdateDialog("4.1.0");
        dialog.Show();

        AssertBorderlessChrome(dialog, 500, 340);
        var icon = IconBorder(dialog);
        Assert.Contains("success", icon.Classes);
        Assert.Equal("✓", Assert.IsType<TextBlock>(icon.Child).Text);
        Assert.Contains("Updates.UpToDate", Texts(dialog));
        Assert.Contains("Updates.NoUpdatesMessage", Texts(dialog));
        Assert.Contains("Updates.CurrentVersion", Texts(dialog));
        var details = dialog.GetLogicalDescendants().OfType<Expander>().Single();
        Assert.Equal("UI.Inspector.Details", details.Header);
        Assert.False(details.IsExpanded);
        AssertButton(Find<Button>(dialog, "OkButton"), "modal-primary", isDefault: true, isCancel: true, shake: null);
    }

    [AvaloniaFact]
    public void NoUpdate_DefaultConstructorShowsDash()
    {
        var dialog = new NoUpdateDialog();
        dialog.Show();

        Assert.Equal("-", Find<TextBlock>(dialog, "CurrentVersionText").Text);
    }

    [AvaloniaFact]
    public void NoUpdate_EscapeAndEnterClose()
    {
        var (escDialog, escClosed) = Open(new NoUpdateDialog("1"));
        PressEscape(escDialog);
        Assert.True(escClosed());

        var (enterDialog, enterClosed) = Open(new NoUpdateDialog("1"));
        PressEnter(enterDialog);
        Assert.True(enterClosed());
    }

    // ---------- SUStatsConfirmDialog ----------

    [AvaloniaFact]
    public void SUStats_LooksAsBefore()
    {
        var dialog = new SUStatsConfirmDialog("S");
        dialog.Show();

        Assert.Equal(600, dialog.Width);
        Assert.Equal(355, dialog.Height);
        Assert.Equal(550, dialog.MinWidth);
        Assert.Equal(325, dialog.MinHeight);
        Assert.Equal(700, dialog.MaxWidth);
        Assert.Equal(425, dialog.MaxHeight);
        Assert.False(dialog.CanResize);
        Assert.False(dialog.ExtendClientAreaToDecorationsHint);
        Assert.NotNull(dialog.Icon);
        AssertSymbolIcon(dialog, Symbol.Info, tone: null);
        Assert.Contains("SUStatsConfirm.Header", Texts(dialog));
        Assert.Contains("SUStatsConfirm.Subtitle", Texts(dialog));
        Assert.Contains("SUStatsConfirm.DetectedConfig", Texts(dialog));
        Assert.Contains("SUStatsConfirm.Question", Texts(dialog));
        AssertButton(ButtonByContent(dialog, "SUStatsConfirm.YesButton"), "modal-primary", isDefault: false, isCancel: false, shake: null);
        AssertButton(ButtonByContent(dialog, "SUStatsConfirm.NoButton"), "modal-danger", isDefault: false, isCancel: false, shake: null);
        AssertButton(ButtonByContent(dialog, "SUStatsConfirm.CancelButton"), "modal-secondary", isDefault: false, isCancel: true, shake: null);
    }

    [AvaloniaFact]
    public void SUStats_EscapeCancelsAndClosingWithoutChoiceLeavesNull()
    {
        var esc = new SUStatsConfirmDialog("S");
        esc.Show();
        PressEscape(esc);
        Assert.False(esc.DialogResult);
        Assert.False(esc.UseStats);

        var x = new SUStatsConfirmDialog("S");
        x.Show();
        x.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(x.DialogResult);
        Assert.False(x.UseStats);
    }

    // ---------- DllUpdateConfirmDialog ----------

    private static DllUpdateInfo DllInfo(int locations) => new()
    {
        DllMod = new ModConfiguration { ModName = "MojDll" },
        NewVersion = "2.0",
        LocationUpdates = Enumerable.Range(1, locations).Select(i => new DllLocationUpdate
        {
            FullMod = new ModConfiguration { ModName = "Full" + i },
            CurrentVersion = "1." + i,
            NewVersion = "2.0"
        }).ToList()
    };

    [AvaloniaFact]
    public void DllUpdateConfirm_ShowsNameVersionLocationsAndTitle()
    {
        var dialog = new DllUpdateConfirmDialog(DllInfo(2));
        dialog.Show();

        AssertBorderlessChrome(dialog, 600, 470);
        AssertSymbolIcon(dialog, Symbol.ArrowSync, tone: null);
        Assert.Equal("DllManager.UpdateConfirm.WindowTitle|MojDll", dialog.Title);
        Assert.Equal("DllManager.UpdateConfirm.Title", Find<TextBlock>(dialog, "TitleText").Text);
        Assert.Equal("MojDll", Find<TextBlock>(dialog, "DllModNameText").Text);
        Assert.Equal("2.0", Find<TextBlock>(dialog, "NewVersionText").Text);
        Assert.Equal("DllManager.UpdateConfirm.LocationCount|2", Find<TextBlock>(dialog, "LocationCountText").Text);
        Assert.Equal(2, Find<ItemsControl>(dialog, "LocationsItemsControl").ItemCount);
        Assert.Contains("DllManager.UpdateConfirm.NewVersionAvailable", Texts(dialog));
        Assert.Contains("DllManager.UpdateConfirm.UpdateInLocations", Texts(dialog));
        Assert.Equal("DllManager.UpdateConfirm.UpdateAllButton", Find<Button>(dialog, "ConfirmButton").Content);
        Assert.Equal("DllManager.UpdateConfirm.CancelButton", Find<Button>(dialog, "CancelButton").Content);
        AssertButton(Find<Button>(dialog, "ConfirmButton"), "modal-primary", isDefault: true, isCancel: false, shake: 6);
        AssertButton(Find<Button>(dialog, "CancelButton"), "modal-secondary", isDefault: false, isCancel: true, shake: null);
    }

    [AvaloniaFact]
    public void DllUpdateConfirm_SingleLocationUsesSingularText()
    {
        var dialog = new DllUpdateConfirmDialog(DllInfo(1));
        dialog.Show();

        Assert.Equal("DllManager.UpdateConfirm.LocationCountSingular", Find<TextBlock>(dialog, "LocationCountText").Text);
    }

    [AvaloniaFact]
    public void DllUpdateConfirm_ButtonsEscapeAndEnterSetResult()
    {
        var (ok, okClosed) = Open(new DllUpdateConfirmDialog(DllInfo(1)));
        Click(Find<Button>(ok, "ConfirmButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(okClosed());
        Assert.True(((DllUpdateConfirmDialog)ok).Result);

        var (cancel, cancelClosed) = Open(new DllUpdateConfirmDialog(DllInfo(1)));
        Click(Find<Button>(cancel, "CancelButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(cancelClosed());
        Assert.False(((DllUpdateConfirmDialog)cancel).Result);

        var (esc, escClosed) = Open(new DllUpdateConfirmDialog(DllInfo(1)));
        PressEscape(esc);
        Assert.True(escClosed());
        Assert.False(((DllUpdateConfirmDialog)esc).Result);

        var (enter, enterClosed) = Open(new DllUpdateConfirmDialog(DllInfo(1)));
        PressEnter(enter);
        Assert.True(enterClosed());
        Assert.True(((DllUpdateConfirmDialog)enter).Result);
    }

    // ---------- UpdateModConfirmDialog ----------

    private static ModUpdateInfo ModInfo(string? current = "1.0", string? next = "2.0", string? among = "2025.1") => new()
    {
        ModName = "MojMod",
        CurrentVersion = current!,
        NewVersion = next!,
        // Brak linku: rozmiar do pobrania nie jest sprawdzany (bez sieci w teście).
        RemoteMod = new ModConfiguration { AmongVersion = among! }
    };

    private static UpdatePreview Preview(params UpdateAddonPreview[] addons) => new()
    {
        TargetVersion = "2.0",
        TargetAmongVersion = "2025.1",
        TargetKey = "2.0|steam|2025.1",
        ConfigStatus = UpdateConfigStatus.NotGuaranteed,
        Addons = addons
    };

    [AvaloniaFact]
    public void UpdateModConfirm_ShowsTextsVersionsAndPreview()
    {
        var addons = new[]
        {
            new UpdateAddonPreview { Name = "A", InstalledVersion = "1", Status = UpdateAddonStatus.Retained },
            new UpdateAddonPreview { Name = "B", InstalledVersion = "1", Status = UpdateAddonStatus.RetainedIncompatible }
        };
        var preview = Preview(addons);
        var dialog = new UpdateModConfirmDialog(ModInfo(), preview);
        dialog.Show();

        AssertBorderlessChrome(dialog, 550, 500);
        AssertSymbolIcon(dialog, Symbol.ArrowSync, tone: null);
        Assert.Equal("Dialogs.UpdateMod.Title", dialog.Title);
        Assert.Equal("Dialogs.UpdateMod.TitleWithName|MojMod", Find<TextBlock>(dialog, "TitleText").Text);
        Assert.Equal("Dialogs.UpdateMod.Message", Find<TextBlock>(dialog, "MessageText").Text);
        Assert.Equal(420, Find<TextBlock>(dialog, "MessageText").MaxWidth);
        Assert.Equal("1.0", Find<TextBlock>(dialog, "CurrentModVersionText").Text);
        Assert.Equal("2.0", Find<TextBlock>(dialog, "NewModVersionText").Text);
        Assert.Equal("2025.1", Find<TextBlock>(dialog, "AmongVersionText").Text);
        Assert.False(Find<Border>(dialog, "DownloadSizeInfoBorder").IsVisible);

        Assert.True(Find<Border>(dialog, "PreviewBorder").IsVisible);
        Assert.Equal("Dialogs.UpdateMod.Preview.Header", Find<TextBlock>(dialog, "PreviewHeaderText").Text);
        Assert.False(Find<TextBlock>(dialog, "PreviewLoadingText").IsVisible);
        Assert.False(Find<TextBlock>(dialog, "PreviewErrorText").IsVisible);
        Assert.Equal("Dialogs.UpdateMod.Preview.ConfigNotGuaranteed", Find<TextBlock>(dialog, "PreviewConfigText").Text);
        var lines = Find<StackPanel>(dialog, "PreviewAddonList").Children.OfType<TextBlock>().ToList();
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("Dialogs.UpdateMod.Preview.Addon.Retained|", lines[0].Text);
        Assert.DoesNotContain("attention", lines[0].Classes);
        Assert.StartsWith("Dialogs.UpdateMod.Preview.Addon.Incompatible|", lines[1].Text);
        Assert.Contains("attention", lines[1].Classes);
        Assert.Contains("preview-addon", lines[1].Classes);

        Assert.Same(preview, dialog.Preview);
        Assert.Equal("2.0", dialog.ApprovedTargetVersion);
        Assert.Equal("2025.1", dialog.ApprovedTargetAmongVersion);
        Assert.Equal("2.0|steam|2025.1", dialog.ApprovedTargetKey);

        Assert.Equal("Dialogs.UpdateMod.UpdateButton", Find<Button>(dialog, "ConfirmButton").Content);
        Assert.Equal("Updates.NoLater", Find<Button>(dialog, "CancelButton").Content);
        AssertButton(Find<Button>(dialog, "ConfirmButton"), "modal-primary", isDefault: true, isCancel: false, shake: 6);
        AssertButton(Find<Button>(dialog, "CancelButton"), "modal-secondary", isDefault: false, isCancel: true, shake: null);
    }

    [AvaloniaFact]
    public void UpdateModConfirm_NoAddonsAndUnknownVersions()
    {
        var dialog = new UpdateModConfirmDialog(ModInfo(current: null, next: null, among: null), Preview());
        dialog.Show();

        Assert.Equal("Dialogs.UpdateMod.UnknownVersion", Find<TextBlock>(dialog, "CurrentModVersionText").Text);
        Assert.Equal("Dialogs.UpdateMod.UnknownVersion", Find<TextBlock>(dialog, "NewModVersionText").Text);
        Assert.Equal("Dialogs.UpdateMod.UnknownVersion", Find<TextBlock>(dialog, "AmongVersionText").Text);
        var line = Assert.Single(Find<StackPanel>(dialog, "PreviewAddonList").Children.OfType<TextBlock>());
        Assert.Equal("Dialogs.UpdateMod.Preview.AddonsNone", line.Text);
    }

    [AvaloniaFact]
    public void UpdateModConfirm_ButtonsEscapeAndEnterSetResult()
    {
        UpdateModConfirmDialog Make() => new(ModInfo(), Preview());

        var (ok, okClosed) = Open(Make());
        Click(Find<Button>(ok, "ConfirmButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(okClosed());
        Assert.True(((UpdateModConfirmDialog)ok).Result);

        var (cancel, _) = Open(Make());
        Click(Find<Button>(cancel, "CancelButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.False(((UpdateModConfirmDialog)cancel).Result);

        var (esc, escClosed) = Open(Make());
        PressEscape(esc);
        Assert.True(escClosed());
        Assert.False(((UpdateModConfirmDialog)esc).Result);

        var (enter, enterClosed) = Open(Make());
        PressEnter(enter);
        Assert.True(enterClosed());
        Assert.True(((UpdateModConfirmDialog)enter).Result);
    }

    // ---------- VelopackUpdateDialog ----------

    private sealed class NullDiagnostics : IDiagnosticsOutput
    {
        public void Write(string line) { }
    }

    private static VelopackUpdateService Service() =>
        new("4.0.0", new ConfigurationBuilder().Build(), new NullDiagnostics());

    [AvaloniaFact]
    public void Velopack_LooksAsBeforeAndShowsVersions()
    {
        var dialog = new VelopackUpdateDialog("4.0.0", VelopackUpdateCheckResult.NoUpdate("4.1.0"), Service());
        dialog.Show();

        AssertBorderlessChrome(dialog, 550, 420);
        AssertSymbolIcon(dialog, Symbol.ArrowSync, tone: null);
        Assert.Equal("Updates.UpdateAvailable", dialog.Title);
        Assert.Contains("Updates.NewVersionAvailable", Texts(dialog));
        Assert.Contains("Updates.DownloadAndInstallQuestion", Texts(dialog));
        Assert.Equal("4.0.0", Find<TextBlock>(dialog, "CurrentVersionText").Text);
        Assert.Equal("4.1.0", Find<TextBlock>(dialog, "NewVersionText").Text);
        Assert.False(Find<StackPanel>(dialog, "ProgressPanel").IsVisible);
        Assert.Equal("Updates.YesUpdate", Find<Button>(dialog, "YesButton").Content);
        Assert.Equal("Updates.NoLater", Find<Button>(dialog, "NoButton").Content);
        AssertButton(Find<Button>(dialog, "YesButton"), "modal-primary", isDefault: true, isCancel: false, shake: null);
        AssertButton(Find<Button>(dialog, "NoButton"), "modal-secondary", isDefault: false, isCancel: true, shake: null);
    }

    [AvaloniaFact]
    public void Velopack_DefaultConstructorShowsDashes()
    {
        var dialog = new VelopackUpdateDialog();
        dialog.Show();

        Assert.Equal("-", Find<TextBlock>(dialog, "CurrentVersionText").Text);
        Assert.Equal("-", Find<TextBlock>(dialog, "NewVersionText").Text);
    }

    [AvaloniaFact]
    public void Velopack_NoAndEscapeClose()
    {
        var (no, noClosed) = Open(new VelopackUpdateDialog("4.0.0", VelopackUpdateCheckResult.NoUpdate("4.1.0"), Service()));
        Click(Find<Button>(no, "NoButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(noClosed());

        var (esc, escClosed) = Open(new VelopackUpdateDialog("4.0.0", VelopackUpdateCheckResult.NoUpdate("4.1.0"), Service()));
        PressEscape(esc);
        Assert.True(escClosed());
    }

    [AvaloniaTheory]
    [InlineData(false, "Updates.MissingDependencies")]
    [InlineData(true, "Updates.MissingUpdateInfo")]
    public void Velopack_YesWithoutUpdateShowsErrorThenCloses(bool initialized, string expectedMessage)
    {
        var dialog = initialized
            ? new VelopackUpdateDialog("4.0.0", VelopackUpdateCheckResult.NoUpdate("4.1.0"), Service())
            : new VelopackUpdateDialog();
        var owner = new Window();
        owner.Show();
        dialog.ShowDialog(owner);
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(Find<Button>(dialog, "YesButton"));
        Dispatcher.UIThread.RunJobs();

        var error = Assert.IsType<MessageDialog>(Assert.Single(dialog.OwnedWindows));
        Assert.Equal("Dialogs.Error.Title", error.Title);
        Assert.Equal(expectedMessage, Find<TextBlock>(error, "MessageText").Text);
        Assert.False(closed);

        error.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }

    // ---------- UpdateProgressDialog / DllUpdateProgressDialog ----------

    [AvaloniaFact]
    public void UpdateProgress_ShowsNameStatusAndPercent()
    {
        var dialog = new UpdateProgressDialog("MojMod");
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(500, dialog.Width);
        Assert.Equal(280, dialog.Height);
        Assert.True(dialog.ExtendClientAreaToDecorationsHint);
        Assert.Equal("Dialogs.Progress.WindowTitle", dialog.Title);
        Assert.Equal("Dialogs.Progress.UpdateLabel|MojMod", Find<TextBlock>(dialog, "ModNameText").Text);
        Assert.Equal("0%", Find<TextBlock>(dialog, "BigPercentText").Text);
        Assert.Equal(0, Find<Border>(dialog, "ProgressFill").Width);
        Assert.Empty(dialog.GetLogicalDescendants().OfType<Button>());

        dialog.UpdateProgress(40, "Pobieranie");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(40, dialog.Progress);
        Assert.Equal("Pobieranie", dialog.Status);
        Assert.Equal("40%", Find<TextBlock>(dialog, "BigPercentText").Text);
        Assert.Equal("40%", Find<TextBlock>(dialog, "PercentText").Text);
        Assert.Equal("Pobieranie", Find<TextBlock>(dialog, "StatusText").Text);
        Assert.Equal(164, Find<Border>(dialog, "ProgressFill").Width, 3);

        dialog.ModName = "Inny";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Dialogs.Progress.UpdateLabel|Inny", Find<TextBlock>(dialog, "ModNameText").Text);
    }

    [AvaloniaFact]
    public void DllUpdateProgress_FillWidthUsesFixedTrack()
    {
        var dialog = new DllUpdateProgressDialog("MojDll");
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(500, dialog.Width);
        Assert.Equal(330, dialog.Height);
        Assert.Empty(dialog.GetLogicalDescendants().OfType<Button>());

        dialog.UpdateProgress(1, 4, "L", "S");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(110, Find<Border>(dialog, "ProgressFill").Width, 3);

        dialog.UpdateProgress(0, 0, "L", "S");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("0%", Find<TextBlock>(dialog, "PercentText").Text);
    }

    // ---------- ChangelogDialog ----------

    [AvaloniaFact]
    public void Changelog_RendersVersionDateSectionsAndButtons()
    {
        var data = new ChangelogData
        {
            Version = "4.1.0",
            Date = "2026-12-15",
            Sections =
            {
                new ChangelogSection { Icon = "🎉", Title = "Nowe", Items = { "a", "b" } },
                new ChangelogSection { TitleKey = "Changelog.Section.Fixes", Title = "zapas", Items = { "c" } }
            }
        };
        // Punkty sekcji biorą pędzel z zasobów aplikacji (aplikacja testowa ich nie ma).
        var resources = Avalonia.Application.Current!.Resources;
        resources["TextSecondaryBrush"] = Avalonia.Media.Brushes.Gray;
        try
        {
            AssertChangelog(data);
        }
        finally
        {
            resources.Remove("TextSecondaryBrush");
        }
    }

    private static void AssertChangelog(ChangelogData data)
    {
        var dialog = new ChangelogDialog(data, new FakeLocalizationService());
        dialog.Show();

        AssertBorderlessChrome(dialog, 550, 480);
        AssertSymbolIcon(dialog, Symbol.Info, tone: null);
        Assert.Equal("Changelog.WindowTitle", dialog.Title);
        Assert.Contains("Changelog.WindowTitle", Texts(dialog));
        // Fake zwraca klucz, więc szablon nie ma {version}/{date}: tekst = klucz.
        Assert.Equal("Changelog.VersionDate", Find<TextBlock>(dialog, "VersionDateText").Text);
        var sections = Find<StackPanel>(dialog, "SectionsContainer").Children.OfType<Border>().ToList();
        Assert.Equal(2, sections.Count);
        Assert.All(sections, s => Assert.Contains("changelog-section", s.Classes));
        var texts = Texts(dialog).ToList();
        Assert.Contains("🎉", texts);
        Assert.Contains("Nowe", texts);
        Assert.Contains("Changelog.Section.Fixes", texts);
        Assert.Contains("•  a", texts);
        Assert.Contains("•  c", texts);
        Assert.Equal("Changelog.CloseButton", Find<Button>(dialog, "CloseButton").Content);
        Assert.Equal("Changelog.GitHubButton", Find<Button>(dialog, "GitHubButton").Content);
        AssertButton(Find<Button>(dialog, "CloseButton"), "modal-primary", isDefault: true, isCancel: true, shake: null);
        AssertButton(Find<Button>(dialog, "GitHubButton"), "modal-secondary", isDefault: false, isCancel: false, shake: null);
    }

    [AvaloniaFact]
    public void Changelog_GitHubWithoutUrlClosesAndEscapeCloses()
    {
        var (gh, ghClosed) = Open(new ChangelogDialog(new ChangelogData(), new FakeLocalizationService()));
        Click(Find<Button>(gh, "GitHubButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.True(ghClosed());

        var (esc, escClosed) = Open(new ChangelogDialog(new ChangelogData(), new FakeLocalizationService()));
        PressEscape(esc);
        Assert.True(escClosed());
    }
}
