using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using SUSModder.Services.Localization;
using SUSModder.ViewModels;
using SUSModder.Views;
using Xunit;

namespace SUSModder.Tests.Views;

// Współdzieli statyczną lokalizację ModInstanceItem (ItemLabels.Initialize), więc nie może biec
// równolegle z innymi klasami modyfikującymi ten sam stan.
[CollectionDefinition("Pack repair view", DisableParallelization = true)]
public sealed class ModPackRepairViewCollection;

[Collection("Pack repair view")]
public sealed class ModPackRepairActionVisibilityTests : IDisposable
{
    private static readonly FieldInfo ServiceProviderField = typeof(App).GetField(
        "_serviceProvider",
        BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly object? _previousServiceProvider;
    private readonly ServiceProvider _serviceProvider;
    private readonly LocalizationService _localization = new();

    public ModPackRepairActionVisibilityTests()
    {
        _previousServiceProvider = ServiceProviderField.GetValue(null);
        _serviceProvider = new ServiceCollection()
            .AddSingleton<ILocalizationService>(_localization)
            .BuildServiceProvider();
        ServiceProviderField.SetValue(null, _serviceProvider);
    }

    [Theory]
    [InlineData("pl", "Sprawdź zestaw ponownie", "Nie udało się sprawdzić zestawu. Nic nie zmieniliśmy.")]
    [InlineData("en", "Check pack again", "We couldn't check the pack. Nothing was changed.")]
    public void PausedCheckErrorShowsInformationAndOneEnabledRecheckButton(
        string culture,
        string expectedAction,
        string expectedReason)
    {
        SetCulture(culture);
        var item = Item(paused: true);
        item.ApplyRepairCheck(ErrorCheck("mod_pack_repair_check_failed"));
        var view = CreateView(item);

        var button = Assert.Single(ButtonsNamed(view, expectedAction));
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(button.IsEnabled);
        Assert.Equal(expectedAction, button.Content);
        Assert.Equal(expectedAction, AutomationProperties.GetName(button));
        AssertVisibleText(view, expectedReason);
    }

    [Theory]
    [InlineData("pl", "Sprawdź zestaw ponownie", "Pliki zestawu zostały zmienione albo nie można ich bezpiecznie sprawdzić. Naprawa nie została uruchomiona.")]
    [InlineData("en", "Check pack again", "The pack files changed or can't be checked safely. Repair was not started.")]
    public void NormalIncompleteRepairShowsInformationAndOneEnabledRecheckButton(
        string culture,
        string expectedAction,
        string expectedReason)
    {
        SetCulture(culture);
        var item = Item(paused: false);
        item.ApplyRepairCheck(new ModPackRepairCheckResult
        {
            InstanceId = item.InstanceId,
            NeedsRepair = true,
            CanRepair = false,
            ErrorCode = "mod_pack_repair_map_mismatch"
        });
        var view = CreateView(item);

        var button = Assert.Single(ButtonsNamed(view, expectedAction));
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(button.IsEnabled);
        AssertVisibleText(view, expectedReason);
    }

    [Theory]
    [InlineData("pl", "Sprawdź zestaw ponownie", "Nie udało się sprawdzić zestawu. Nic nie zmieniliśmy.")]
    [InlineData("en", "Check pack again", "We couldn't check the pack. Nothing was changed.")]
    public void NormalCheckErrorShowsInformationAndOneEnabledRecheckButton(
        string culture,
        string expectedAction,
        string expectedReason)
    {
        SetCulture(culture);
        var item = Item(paused: false);
        item.ApplyRepairCheck(ErrorCheck("mod_pack_repair_check_failed"));
        var view = CreateView(item);

        var button = Assert.Single(ButtonsNamed(view, expectedAction));
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(button.IsEnabled);
        AssertVisibleText(view, expectedReason);
    }

    [Theory]
    [InlineData("pl", "Napraw zestaw")]
    [InlineData("en", "Repair pack")]
    public void NormalRepairablePackShowsRepairWithoutRecheck(string culture, string expectedAction)
    {
        SetCulture(culture);
        var item = Item(paused: false);
        item.ApplyRepairCheck(new ModPackRepairCheckResult
        {
            InstanceId = item.InstanceId,
            NeedsRepair = true,
            CanRepair = true,
            InstalledAmongVersion = "2026.11.10",
            RequiredAmongVersion = "2026.11.20",
            CheckToken = "checked-token"
        });
        var view = CreateView(item);

        var button = Assert.Single(ButtonsNamed(view, expectedAction));
        Assert.True(button.IsEffectivelyVisible);
        Assert.True(button.IsEnabled);
        var recheck = Assert.Single(ButtonsNamed(view, _localization.Get("UI.Packs.Repair.RecheckAction")));
        Assert.False(recheck.IsEffectivelyVisible);
    }

    private void SetCulture(string culture)
    {
        _localization.ChangeCulture(culture);
        Support.ItemLabels.Initialize(_localization, culture);
    }

    private static ModInstanceItem Item(bool paused) => new(new ModInstance
    {
        InstanceId = "instance-1",
        DisplayName = "Test pack",
        BaseModName = "Test mod",
        FullModVersion = "1.2.3",
        AmongVersion = "2026.11.10",
        Platform = "steam",
        Origin = paused ? ModInstanceOrigins.RepairInProgress : ModInstanceOrigins.SharedPack,
        RepairPausedOrigin = paused ? ModInstanceOrigins.SharedPack : null,
        SourcePackCode = "PACK-1234"
    }, null, 0, false);

    private static ModPackRepairCheckResult ErrorCheck(string errorCode) => new()
    {
        InstanceId = "instance-1",
        ErrorCode = errorCode,
        CanRepair = false
    };

    private static PackInstanceDetailDrawer CreateView(ModInstanceItem item)
    {
        var view = new PackInstanceDetailDrawer();
        var grid = (Grid)((Border)view.Content!).Child!;
        grid.DataContext = item;
        Dispatcher.UIThread.RunJobs();
        return view;
    }

    private static IEnumerable<Button> ButtonsNamed(PackInstanceDetailDrawer view, string name) =>
        view.GetLogicalDescendants()
            .OfType<Button>()
            .Where(button => AutomationProperties.GetName(button) == name);

    private static void AssertVisibleText(PackInstanceDetailDrawer view, string expected) =>
        Assert.Contains(view.GetLogicalDescendants().OfType<TextBlock>(),
            text => text.Text == expected && text.IsEffectivelyVisible);

    public void Dispose()
    {
        ServiceProviderField.SetValue(null, _previousServiceProvider);
        _serviceProvider.Dispose();
        Support.ItemLabels.Initialize(new LocalizationService(), "pl");
    }
}
