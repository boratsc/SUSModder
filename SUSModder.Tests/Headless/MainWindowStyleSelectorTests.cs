using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.ViewModels;
using SUSModder.Views;
using Xunit;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-96: style okna głównego nie mogą wywracać aplikacji, gdy w oknie pojawi się przycisk z Tag innego typu niż bool
/// (kreator zestawu dodaje "Edytuj" z Tag = indeks). Selektor [Tag=True] konwertował "True" na typ bieżącego Tag
/// i rzucał ArgumentException przy podpięciu kontrolki do drzewa.
/// </summary>
public sealed class MainWindowStyleSelectorTests : HeadlessViewTestBase
{
    public MainWindowStyleSelectorTests() : base(s => s.AddSingleton<ToastService>()) { }

    [AvaloniaTheory]
    [InlineData(5)]
    [InlineData(2.5)]
    public void ButtonWithNonBoolTag_AttachedInMainWindow_DoesNotThrow(object tag)
    {
        var main = new MainWindow { Width = 1270, Height = 960 };
        main.Show();
        var host = main.GetVisualDescendants().OfType<Panel>().First();

        var button = new Button { Tag = tag, Content = "Edytuj" };
        host.Children.Add(button);
        Dispatcher.UIThread.RunJobs();

        Assert.True(button.IsAttachedToVisualTree());
        main.Close();
    }
}

/// <summary>SUS-96: zaznaczenie zestawu w panelu bocznym przez flagę IsSidebarSelected (zamiast Tag=True).</summary>
public sealed class SidebarPackSelectionTests : MainWindowHeadlessTestBase
{
    [AvaloniaFact]
    public async Task SelectingPackInstance_MovesSidebarSelectedFlag()
    {
        var vm = await CreateViewModelAsync();
        var first = new ModInstanceItem(new SUSModder.Core.Models.ModInstance { InstanceId = "a", DisplayName = "A" }, null, 0, false);
        var second = new ModInstanceItem(new SUSModder.Core.Models.ModInstance { InstanceId = "b", DisplayName = "B" }, null, 0, false);

        vm.SelectedPackInstance = first;
        Assert.True(first.IsSidebarSelected);

        vm.SelectedPackInstance = second;
        Assert.False(first.IsSidebarSelected);
        Assert.True(second.IsSidebarSelected);

        vm.SelectedPackInstance = null;
        Assert.False(second.IsSidebarSelected);
    }
}
