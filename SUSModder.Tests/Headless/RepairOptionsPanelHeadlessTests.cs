using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 5: RepairOptionsPanel na prawdziwym MainWindowViewModel. ExecuteRepairOptionCommand NIGDY nie jest
/// wykonywana (certutil, PowerShell, wf.msc, logowanie Epic): sprawdzamy tylko powiązanie, parametr i dostępność.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class RepairOptionsPanelHeadlessTests : MainWindowHeadlessTestBase
{
    private async Task<(MainWindowViewModel Vm, RepairOptionsPanel Panel, Window Window)> OpenAsync()
    {
        var vm = await CreateViewModelAsync();
        var panel = new RepairOptionsPanel { DataContext = vm };
        return (vm, panel, Host(panel));
    }

    private static Button Option(RepairOptionsPanel panel, string parameter) =>
        All<Button>(panel).Single(b => Equals(b.CommandParameter, parameter));

    [AvaloniaFact]
    public async Task Panel_ListsEightRepairButtonsInOrder()
    {
        var (_, panel, window) = await OpenAsync();

        var parameters = All<Button>(panel).Select(b => b.CommandParameter).ToArray();
        Assert.Equal(new object[]
        {
            "BlackScreen", "Certificates", "Regions", "Firewall", "SteamLoginCheck", "EnvironmentCheck", "EpicLogout", "EpicLogin",
        }, parameters);
        window.Close();
    }

    [AvaloniaFact]
    public async Task EveryButton_IsBoundToExecuteRepairOptionCommand()
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.All(All<Button>(panel), b => Assert.Same(vm.ExecuteRepairOptionCommand, b.Command));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("BlackScreen", "UI.Repair.BlackScreen")]
    [InlineData("Certificates", "UI.Repair.Certificates")]
    [InlineData("Regions", "UI.Repair.Regions")]
    [InlineData("Firewall", "UI.Repair.Firewall")]
    [InlineData("SteamLoginCheck", "UI.Repair.SteamLoginCheck")]
    [InlineData("EnvironmentCheck", "UI.Repair.EnvironmentCheck")]
    public async Task Option_ShowsItsTitleAndDescription(string parameter, string keyPrefix)
    {
        var (_, panel, window) = await OpenAsync();

        var texts = Texts(Option(panel, parameter)).ToArray();
        Assert.Contains(keyPrefix + ".Title", texts);
        Assert.Contains(keyPrefix + ".Description", texts);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("BlackScreen")]
    [InlineData("Certificates")]
    [InlineData("Regions")]
    [InlineData("Firewall")]
    [InlineData("EnvironmentCheck")]
    public async Task PlatformIndependentOptions_AreEnabledOnBothPlatforms(string parameter)
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.True(Option(panel, parameter).IsEnabled);
        vm.IsRepairSteamPlatform = false;
        Dispatcher.UIThread.RunJobs();
        Assert.True(Option(panel, parameter).IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SteamPlatformDefault_EnablesSteamLoginCheckAndDisablesEpicButtons()
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.True(vm.IsRepairSteamPlatform);
        Assert.True(Option(panel, "SteamLoginCheck").IsEnabled);
        Assert.False(Option(panel, "EpicLogout").IsEnabled);
        Assert.False(Option(panel, "EpicLogin").IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task EpicPlatform_EnablesEpicButtonsAndDisablesSteamLoginCheck()
    {
        var (vm, panel, window) = await OpenAsync();

        vm.IsRepairSteamPlatform = false;
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsRepairEpicPlatform);
        Assert.False(Option(panel, "SteamLoginCheck").IsEnabled);
        Assert.True(Option(panel, "EpicLogout").IsEnabled);
        Assert.True(Option(panel, "EpicLogin").IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SwitchingPlatformBack_RestoresSteamState()
    {
        var (vm, panel, window) = await OpenAsync();

        vm.IsRepairSteamPlatform = false;
        vm.IsRepairSteamPlatform = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(Option(panel, "SteamLoginCheck").IsEnabled);
        Assert.False(Option(panel, "EpicLogin").IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task EpicSection_ShowsTitleDescriptionAndLabelledButtons()
    {
        var (_, panel, window) = await OpenAsync();

        var texts = Texts(panel).ToArray();
        Assert.Contains("UI.Repair.EpicAuth.Title", texts);
        Assert.Contains("UI.Repair.EpicAuth.Description", texts);
        Assert.Contains("UI.Repair.EpicAuth.Logout", Texts(Option(panel, "EpicLogout")));
        Assert.Contains("UI.Repair.EpicAuth.Login", Texts(Option(panel, "EpicLogin")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Buttons_AreVisibleAndCommandCanExecute()
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.All(All<Button>(panel), b => Assert.True(b.IsEffectivelyVisible));
        // CanExecute komendy (poza IsEnabled przycisku) nie blokuje żadnego parametru: o dostępności decyduje platforma.
        Assert.All(All<Button>(panel), b => Assert.True(((System.Windows.Input.ICommand)vm.ExecuteRepairOptionCommand).CanExecute(b.CommandParameter)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var (_, _, window) = await OpenAsync();

        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
