using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: okno błędu uruchomienia przez Epic - log, nazwa moda w instrukcji, kopiowanie i zamknięcie.</summary>
public sealed class EpicErrorDialogHeadlessTests : HeadlessViewTestBase
{
    private static EpicErrorDialog Open(string mod = "Super Mod", string log = "linia 1\nlinia 2")
    {
        var dialog = new EpicErrorDialog(mod, log);
        dialog.Show();
        return dialog;
    }

    [AvaloniaFact]
    public void Dialog_UsesLocalizedWindowTitle()
    {
        Assert.Equal("Errors.EpicLaunchError.Title", Open().Title);
    }

    [AvaloniaFact]
    public void Dialog_ShowsLocalizedHeader()
    {
        Assert.Equal("Errors.EpicLaunchError.Header", ByClass(Open(), "modal-title").Text);
    }

    [AvaloniaFact]
    public void LogTextBox_IsReadOnlyAndShowsLogContent()
    {
        var box = Open().FindControl<TextBox>("LogTextBox")!;
        Assert.True(box.IsReadOnly);
        Assert.True(box.AcceptsReturn);
        Assert.Equal("linia 1\nlinia 2", box.Text);
    }

    [AvaloniaFact]
    public void LogTextBox_EmptyLogStaysEmpty()
    {
        Assert.True(string.IsNullOrEmpty(Open(log: "").FindControl<TextBox>("LogTextBox")!.Text));
    }

    [AvaloniaFact]
    public void LogTextBox_FollowsViewModelLogChange()
    {
        var dialog = Open();
        ((EpicErrorDialogViewModel)dialog.DataContext!).LogContent = "nowy log";
        Assert.Equal("nowy log", dialog.FindControl<TextBox>("LogTextBox")!.Text);
    }

    // Inlines opisane jako lista: "[typ:'tekst'|klasy]", żeby komunikat asercji pokazał realną strukturę.
    private static string Describe(EpicErrorDialog dialog)
    {
        var tb = All<TextBlock>(dialog).Single(t => t.Classes.Contains("instruction-text"));
        return string.Join(" ", tb.Inlines!.Select(i =>
            $"[{i.GetType().Name}:'{(i as Run)?.Text}'|{string.Join(',', i.Classes)}]"));
    }

    // Niepuste Run-y; białe znaki między elementami XAML nie są częścią kontraktu.
    private static string[] InstructionRuns(EpicErrorDialog dialog) =>
        All<TextBlock>(dialog).Single(t => t.Classes.Contains("instruction-text"))
            .Inlines!.OfType<Run>().Select(r => r.Text ?? "").Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();

    [AvaloniaFact]
    public void Instruction_HighlightsModNameBetweenLocalizedParts()
    {
        var dialog = Open(mod: "Moj Mod");
        var runs = InstructionRuns(dialog);
        Assert.True(runs.SequenceEqual(new[]
        {
            "Errors.EpicLaunchError.InstructionPrefix", "Moj Mod", "Errors.EpicLaunchError.InstructionSuffix"
        }), $"Inlines instrukcji: {Describe(dialog)}");
    }

    [AvaloniaFact]
    public void Instruction_FollowsModNameChange()
    {
        var dialog = Open(mod: "A");
        ((EpicErrorDialogViewModel)dialog.DataContext!).ModName = "B";
        var runs = InstructionRuns(dialog);
        Assert.True(runs.Contains("B") && !runs.Contains("A"), $"Inlines po zmianie ModName: {Describe(dialog)}");
    }

    [AvaloniaFact]
    public void Buttons_HaveLocalizedLabelsAndBoundCommands()
    {
        var dialog = Open();
        var vm = (EpicErrorDialogViewModel)dialog.DataContext!;
        Assert.Equal("Errors.EpicLaunchError.CopyLogButton", ButtonFor(dialog, vm.CopyLogCommand).Content);
        var close = ButtonFor(dialog, vm.CloseCommand);
        Assert.Equal("Errors.EpicLaunchError.CloseButton", close.Content);
        Assert.True(close.IsDefault);
        Assert.True(close.IsCancel);
    }

    [AvaloniaFact]
    public void CloseButton_ClosesWindow()
    {
        var dialog = Open();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Press(ButtonFor(dialog, ((EpicErrorDialogViewModel)dialog.DataContext!).CloseCommand));

        Assert.True(closed);
    }

    [AvaloniaFact]
    public void CopyLogButton_DoesNotThrowOrCloseWindow()
    {
        var dialog = Open();
        var vm = (EpicErrorDialogViewModel)dialog.DataContext!;
        var closed = false;
        var faulted = false;
        dialog.Closed += (_, _) => closed = true;
        vm.CopyLogCommand.ThrownExceptions.Subscribe(_ => faulted = true);

        Press(ButtonFor(dialog, vm.CopyLogCommand));

        Assert.False(faulted);
        Assert.False(closed);
    }
}
