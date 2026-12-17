using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: panele po instalacji moda (sukces i błąd) - teksty, widoczność, checkboxy, komendy.</summary>
public sealed class PostInstallViewsHeadlessTests : HeadlessViewTestBase
{
    private static (PostInstallSuccessView View, PostInstallSuccessViewModel Vm) Success(
        bool supportsDll = true, bool defaultAutoUpdate = true, bool showAutoUpdate = true)
    {
        var vm = new PostInstallSuccessViewModel("Super Mod", 7, "1.2.3", supportsDll,
            new FakeLocalizationService(), defaultAutoUpdate, showAutoUpdate);
        var view = new PostInstallSuccessView { DataContext = vm };
        Host(view);
        return (view, vm);
    }

    private static (PostInstallFailureView View, PostInstallFailureViewModel Vm) Failure(
        string error = "boom", string log = "linia logu")
    {
        var vm = new PostInstallFailureViewModel("Super Mod", error, log, new FakeLocalizationService());
        var view = new PostInstallFailureView { DataContext = vm };
        Host(view);
        return (view, vm);
    }

    private static CheckBox CheckBoxByContent(Control root, string content) =>
        All<CheckBox>(root).Single(c => Equals(c.Content, content));

    // ---- sukces ----

    [AvaloniaFact]
    public void Success_ShowsTitleAndTitleWithModName()
    {
        var (view, _) = Success();
        Assert.Equal("Dialogs.PostInstallSuccess.Title", ByClass(view, "modal-title").Text);
        Assert.Equal("Dialogs.PostInstallSuccess.TitleWithName|Super Mod", ByClass(view, "modal-message", 0).Text);
    }

    [AvaloniaFact]
    public void Success_DllHintVisibleOnlyWhenModSupportsDll()
    {
        var withDll = Success(supportsDll: true);
        var hint = ByClass(withDll.View, "modal-message", 1);
        Assert.True(hint.IsVisible);
        Assert.Equal("Dialogs.PostInstallSuccess.Message", hint.Text);
    }

    [AvaloniaFact]
    public void Success_DllHintHiddenWhenModHasNoDllSupport()
    {
        var (view, _) = Success(supportsDll: false);
        var hint = ByClass(view, "modal-message", 1);
        Assert.False(hint.IsVisible);
        Assert.Equal("Dialogs.PostInstallSuccess.MessageNoDll", hint.Text);
    }

    [AvaloniaFact]
    public void Success_LaunchButtonShowsLabelAndLaunchesGame()
    {
        var (view, vm) = Success();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        var launch = ButtonFor(view, vm.LaunchCommand);

        Assert.Contains("Dialogs.PostInstallSuccess.LaunchButton", Texts(launch));
        Press(launch);

        Assert.Equal(PostInstallAction.Launch, vm.Result);
        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public void Success_DismissButtonUsesWindowCloseLabelAndDismisses()
    {
        var (view, vm) = Success();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        var dismiss = ButtonFor(view, vm.DismissCommand);

        Assert.Equal("UI.Window.Close", dismiss.Content);
        Press(dismiss);

        Assert.Equal(PostInstallAction.Dismiss, vm.Result);
        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public void Success_AddDllButtonSetsAddDllResult()
    {
        var (view, vm) = Success();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        var add = ButtonFor(view, vm.AddDllCommand);

        Assert.Equal("Dialogs.PostInstallSuccess.AddDllButton", add.Content);
        Press(add);

        Assert.Equal(PostInstallAction.AddDll, vm.Result);
        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public void Success_ChangelogButtonRaisesEventWithoutClosing()
    {
        var (view, vm) = Success();
        var changelog = 0;
        var closed = 0;
        vm.ChangelogRequested += (_, _) => changelog++;
        vm.CloseRequested += (_, _) => closed++;

        Press(ButtonFor(view, vm.ShowChangelogCommand));

        Assert.Equal(1, changelog);
        Assert.Equal(0, closed);
        Assert.Equal(PostInstallAction.Dismiss, vm.Result);
    }

    [AvaloniaFact]
    public void Success_AutoUpdateCheckboxVisibleAndCheckedByDefault()
    {
        var (view, _) = Success();
        var box = CheckBoxByContent(view, "Dialogs.PostInstallSuccess.AutoUpdate");
        Assert.True(box.IsVisible);
        Assert.True(box.IsChecked);
    }

    [AvaloniaFact]
    public void Success_AutoUpdateCheckboxHiddenForPinnedVersion()
    {
        var (view, _) = Success(showAutoUpdate: false);
        Assert.False(CheckBoxByContent(view, "Dialogs.PostInstallSuccess.AutoUpdate").IsVisible);
    }

    [AvaloniaFact]
    public void Success_AutoUpdateCheckboxReflectsDefaultOffAndWritesBack()
    {
        var (view, vm) = Success(defaultAutoUpdate: false);
        var box = CheckBoxByContent(view, "Dialogs.PostInstallSuccess.AutoUpdate");
        Assert.False(box.IsChecked);

        box.IsChecked = true;

        Assert.True(vm.AutoUpdateEnabled);
    }

    [AvaloniaFact]
    public void Success_DontShowAgainStartsUncheckedAndWritesBack()
    {
        var (view, vm) = Success();
        var box = CheckBoxByContent(view, "Dialogs.PostInstallSuccess.DontShowAgain");
        Assert.False(box.IsChecked);

        box.IsChecked = true;

        Assert.True(vm.DontShowAgain);
    }

    [AvaloniaFact]
    public void Success_ViewModelChangeUpdatesCheckbox()
    {
        var (view, vm) = Success();
        vm.DontShowAgain = true;
        Assert.True(CheckBoxByContent(view, "Dialogs.PostInstallSuccess.DontShowAgain").IsChecked);
    }

    [AvaloniaFact]
    public void Success_DiscordCtaInDetailsExpanderHasTextsAndCommand()
    {
        var (view, vm) = Success();
        var expander = All<Expander>(view).Single();
        Assert.Equal("UI.Inspector.Details", expander.Header);
        var texts = Texts(expander).ToArray();
        Assert.Contains("RecommendedDiscords.OfficialHub.PostInstallCtaTitle", texts);
        Assert.Contains("RecommendedDiscords.OfficialHub.PostInstallCtaDescription", texts);
        var cta = ButtonFor(expander, vm.OpenDiscordHubCommand);
        Assert.Equal("RecommendedDiscords.OfficialHub.JoinButton", cta.Content);
    }

    // ---- błąd ----

    [AvaloniaFact]
    public void Failure_ShowsTitleWithNameAndGivenErrorMessage()
    {
        var (view, _) = Failure(error: "Brak miejsca na dysku");
        Assert.Equal("Dialogs.PostInstallFailure.TitleWithName|Super Mod", ByClass(view, "modal-title").Text);
        Assert.Equal("Brak miejsca na dysku", ByClass(view, "modal-message").Text);
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("   ")]
    public void Failure_BlankErrorFallsBackToGenericInstallFailedMessage(string error)
    {
        var (view, _) = Failure(error: error);
        Assert.Equal("Dialogs.Error.InstallFailed", ByClass(view, "modal-message").Text);
    }

    [AvaloniaFact]
    public void Failure_LogBoxIsReadOnlyAndShowsLog()
    {
        var (view, _) = Failure(log: "linia 1\nlinia 2");
        var box = All<TextBox>(view).Single();
        Assert.True(box.IsReadOnly);
        Assert.True(box.AcceptsReturn);
        Assert.Equal("linia 1\nlinia 2", box.Text);
    }

    [AvaloniaFact]
    public void Failure_EmptyLogShowsPlaceholderText()
    {
        var (view, _) = Failure(log: "");
        Assert.Equal("Dialogs.PostInstallFailure.LogEmpty", All<TextBox>(view).Single().Text);
    }

    [AvaloniaFact]
    public void Failure_DetailsSectionShowsLabelsAndDiagnosticButtons()
    {
        var (view, vm) = Failure();
        var texts = Texts(view).ToArray();
        Assert.Contains("Dialogs.PostInstallFailure.LogLabel", texts);
        Assert.Contains("Dialogs.PostInstallFailure.DiagnosticActionsTitle", texts);
        Assert.Equal("Dialogs.PostInstallFailure.OpenAiSupportButton", ButtonFor(view, vm.OpenAiSupportCommand).Content);
        Assert.Equal("Dialogs.PostInstallFailure.CopyLogButton", ButtonFor(view, vm.CopyLogCommand).Content);
    }

    [AvaloniaFact]
    public void Failure_RetryButtonRaisesRetryWithoutClosing()
    {
        var (view, vm) = Failure();
        var retry = 0;
        var closed = 0;
        vm.RetryRequested += (_, _) => retry++;
        vm.CloseRequested += (_, _) => closed++;
        var button = ButtonFor(view, vm.RetryCommand);

        Assert.Contains("Dialogs.PostInstallFailure.RetryButton", Texts(button));
        Press(button);

        Assert.Equal(1, retry);
        Assert.Equal(0, closed);
    }

    [AvaloniaFact]
    public void Failure_CloseButtonRaisesCloseRequested()
    {
        var (view, vm) = Failure();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        var button = ButtonFor(view, vm.CloseCommand);

        Assert.Equal("Dialogs.PostInstallFailure.CloseButton", button.Content);
        Press(button);

        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public void Failure_AiSupportButtonRaisesAiSupportRequested()
    {
        var (view, vm) = Failure();
        var requests = 0;
        vm.AiSupportRequested += (_, _) => requests++;

        Press(ButtonFor(view, vm.OpenAiSupportCommand));

        Assert.Equal(1, requests);
    }

    [AvaloniaFact]
    public void Failure_CopyLogWithoutDesktopLifetimeDoesNotThrow()
    {
        var (view, vm) = Failure();
        var faulted = false;
        vm.CopyLogCommand.ThrownExceptions.Subscribe(_ => faulted = true);

        Press(ButtonFor(view, vm.CopyLogCommand));

        Assert.False(faulted);
    }
}
