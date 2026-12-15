using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: ekran pierwszego uruchomienia (nie znaleziono Among Us) - render, kroki, komendy.</summary>
public sealed class AmongUsNotFoundViewHeadlessTests : HeadlessViewTestBase
{
    private static (AmongUsNotFoundView View, AmongUsNotFoundViewModel Vm) Create()
    {
        var vm = new AmongUsNotFoundViewModel(new FakeLocalizationService());
        var view = new AmongUsNotFoundView { DataContext = vm };
        Host(view);
        return (view, vm);
    }

    [AvaloniaFact]
    public void Title_IsBoundFromViewModel()
    {
        var (view, _) = Create();
        Assert.Equal("Dialogs.AmongUsNotFound.Title", ByClass(view, "modal-title").Text);
    }

    [AvaloniaFact]
    public void FirstRunMessage_IsLocalizedFromXamlKey()
    {
        var (view, _) = Create();
        Assert.Equal("Dialogs.AmongUsNotFound.FirstRunMessage", ByClass(view, "modal-message").Text);
    }

    [AvaloniaFact]
    public void Steps_AreNumberedOneToThree()
    {
        var (view, _) = Create();
        var numbers = All<Border>(view).Where(b => b.Classes.Contains("modal-step-number"))
            .Select(b => ((TextBlock)b.Child!).Text).ToArray();
        Assert.Equal(new[] { "1", "2", "3" }, numbers);
    }

    [AvaloniaFact]
    public void Steps_UseLocalizedTitlesAndDescriptions()
    {
        var (view, _) = Create();
        var titles = All<TextBlock>(view).Where(t => t.Classes.Contains("modal-step-title")).Select(t => t.Text);
        var descs = All<TextBlock>(view).Where(t => t.Classes.Contains("modal-step-desc")).Select(t => t.Text);
        Assert.Equal(new[] { 1, 2, 3 }.Select(i => $"Dialogs.AmongUsNotFound.Step{i}Title"), titles);
        Assert.Equal(new[] { 1, 2, 3 }.Select(i => $"Dialogs.AmongUsNotFound.Step{i}Desc"), descs);
    }

    [AvaloniaFact]
    public void BrowseButton_ShowsLabelFromViewModel()
    {
        var (view, vm) = Create();
        var button = ButtonFor(view, vm.BrowseCommand);
        Assert.Contains("Dialogs.AmongUsNotFound.BrowseButton", Texts(button));
    }

    [AvaloniaFact]
    public void CloseButton_ShowsLabelFromViewModel()
    {
        var (view, vm) = Create();
        Assert.Equal("Dialogs.AmongUsNotFound.CloseButton", ButtonFor(view, vm.CloseCommand).Content);
    }

    [AvaloniaFact]
    public void DefaultResult_IsClose()
    {
        var (_, vm) = Create();
        Assert.Equal(AmongUsNotFoundResult.Close, vm.Result);
    }

    [AvaloniaFact]
    public void BrowseCommand_SetsBrowseResultAndRequestsClose()
    {
        var (view, vm) = Create();
        var closeRequests = 0;
        vm.CloseRequested += (_, _) => closeRequests++;

        Press(ButtonFor(view, vm.BrowseCommand));

        Assert.Equal(AmongUsNotFoundResult.Browse, vm.Result);
        Assert.Equal(1, closeRequests);
    }

    [AvaloniaFact]
    public void CloseCommand_KeepsCloseResultAndRequestsClose()
    {
        var (view, vm) = Create();
        var closeRequests = 0;
        vm.CloseRequested += (_, _) => closeRequests++;

        Press(ButtonFor(view, vm.CloseCommand));

        Assert.Equal(AmongUsNotFoundResult.Close, vm.Result);
        Assert.Equal(1, closeRequests);
    }

    [AvaloniaFact]
    public void DetailsExpander_HasHeaderAndMessageAndStartsCollapsed()
    {
        var (view, _) = Create();
        var expander = All<Expander>(view).Single();
        Assert.Equal("UI.Inspector.Details", expander.Header);
        Assert.False(expander.IsExpanded);
        Assert.Equal("Dialogs.AmongUsNotFound.Message", ((TextBlock)expander.Content!).Text);
    }
}
