using System.Net;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Models;
using SUSModder.ViewModels;
using SUSModder.Views;
using ModBrowserTab = SUSModder.ViewModels.MainWindowViewModel.ModBrowserTab;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 7: RolesPanel i RoleDetailDrawer na prawdziwym MainWindowViewModel. Role przychodzą z fałszywego API
/// (OfflineHttpHandler skryptuje /api/v2/roles), lokalizacja zwraca klucze. Poziom A to mody z rolami, poziom B role moda.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class RolesPanelHeadlessTests : MainWindowHeadlessTestBase
{
    private const string RolesPath = "/api/v2/roles";
    private const int AlphaId = 10;
    private const int BetaId = 20;

    // Alpha (4 role, w katalogu): Sheriff, Jester, Bait, Ghost. Beta (2 role, poza katalogiem): Phantom (v2) i Medic (legacy modId).
    private const string RolesJson = """
    {"data":[
      {"id":1,"name":"Sheriff","description":"Strzela do podejrzanych","category":"Crewmate","type":"Role",
       "mods":[{"id":10,"name":"Alpha"}],
       "abilities":[{"name":"Shoot","icon":"","description":"Zabija wskazanego gracza"},{"name":"Reload","icon":"","description":""}]},
      {"id":2,"name":"Jester","description":"","category":"Neutral","type":"Role","mods":[{"id":10,"name":"Alpha"}],"abilities":[]},
      {"id":3,"name":"Bait","description":"Przynęta","category":"Crewmate","type":"Modifier","mods":[{"id":10,"name":"Alpha"}],"abilities":[]},
      {"id":6,"name":"Ghost","description":"Duch","category":"Crewmate","type":"","mods":[{"id":10,"name":"Alpha"}],"abilities":[]},
      {"id":4,"name":"Phantom","description":"Niewidzialny","category":"IMPOSTOR","type":"Role","mods":[{"id":20,"name":"Beta"}],"abilities":[]},
      {"id":5,"name":"Medic","description":"Leczy","category":"Crewmate","type":"Role","modId":20,"modName":"Beta","mods":[],"abilities":[]}
    ]}
    """;

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), $"Warunek nie został spełniony w limicie czasu: {what}.");
    }

    private static void Run(System.Windows.Input.ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter));
        command.Execute(parameter);
        Dispatcher.UIThread.RunJobs();
    }

    private async Task<(MainWindowViewModel Vm, RolesPanel Panel, Window Window)> OpenAsync(
        string? rolesBody = RolesJson,
        ApiConnectionStatus api = ApiConnectionStatus.Online,
        bool openTab = true)
    {
        if (rolesBody != null)
            Http.Script(RolesPath, () => Json(rolesBody));
        var vm = await CreateViewModelAsync(new ModConfiguration { Id = AlphaId, ModName = "Alpha", ModType = "full" });
        vm.ApiStatus = api;
        var panel = new RolesPanel { DataContext = vm };
        var window = Host(panel);
        if (openTab)
        {
            vm.ActiveBrowserTab = ModBrowserTab.Roles;
            await WaitUntilAsync(() => !vm.IsRolesLoading, "koniec ładowania ról");
            window.UpdateLayout();
        }
        return (vm, panel, window);
    }

    // Logiczni przodkowie, bo treść przycisku (np. "wróć") nie ma drzewa wizualnego, dopóki przycisk nie przejdzie layoutu,
    // a IsEffectivelyVisible dla takiego tekstu zwraca prawdę mimo schowanego rodzica.
    private static bool IsShown(Control c) => c.GetSelfAndLogicalAncestors().OfType<Control>().All(x => x.IsVisible);

    private static bool TextVisible(Control root, string text) =>
        All<TextBlock>(root).Any(t => t.Text == text && IsShown(t));

    private static ListBox ModsList(RolesPanel p) => p.FindControl<ListBox>("RoleModsListBox")!;

    private static ListBox RolesList(RolesPanel p) => p.FindControl<ListBox>("ModRolesListBox")!;

    private static ComboBox Combo(RolesPanel p, string name) =>
        All<ComboBox>(p).Single(c => AutomationProperties.GetName(c) == name);

    private static IEnumerable<Button> VisibleButtons(Control root, System.Windows.Input.ICommand command) =>
        All<Button>(root).Where(b => ReferenceEquals(b.Command, command) && b.IsEffectivelyVisible);

    private static string[] Names(IEnumerable<RoleListItem> items) => items.Select(i => i.Name).ToArray();

    private static void OpenAlpha(MainWindowViewModel vm) =>
        Run(vm.SelectRoleModCommand, vm.RoleMods.Single(g => g.ModId == AlphaId));

    // ---------- start i poziom A ----------

    [AvaloniaFact]
    public async Task BeforeTabIsOpened_NothingIsShownAndRolesAreNotFetched()
    {
        var (vm, panel, window) = await OpenAsync(openTab: false);

        Assert.False(vm.IsRolesTab);
        Assert.False(vm.IsRoleModsLevelVisible);
        Assert.False(ModsList(panel).IsEffectivelyVisible);
        Assert.False(TextVisible(panel, "UI.Tabs.Roles"));
        Assert.Empty(vm.RoleMods);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelA_ListsModsAlphabeticallyWithRoleCounts()
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.True(vm.IsRoleModsLevelVisible);
        Assert.True(ModsList(panel).IsEffectivelyVisible);
        Assert.Equal(new[] { "Alpha", "Beta" }, vm.RoleMods.Select(g => g.Name).ToArray());
        Assert.Equal(2, ModsList(panel).ItemCount);
        // 4 i 2 role: forma "few" w kluczach pluralizacji.
        Assert.Equal("UI.Roles.RoleCountFew|4", vm.RoleMods[0].RoleCountText);
        Assert.Equal("UI.Roles.RoleCountFew|2", vm.RoleMods[1].RoleCountText);
        Assert.Equal("UI.Roles.RoleCountLabel|4", vm.RoleMods[0].RoleCountLabel);
        Assert.True(TextVisible(panel, "UI.Roles.RoleCountFew|4"));
        Assert.True(TextVisible(panel, "Alpha"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelA_Header_ShowsTitleSubtitleAndSearchBoxOnly()
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.True(TextVisible(panel, "UI.Tabs.Roles"));
        Assert.True(TextVisible(panel, "UI.Roles.ModsSubtitle"));
        var search = All<TextBox>(panel).Single(t => t.IsEffectivelyVisible);
        Assert.Equal("UI.Roles.SearchModsPlaceholder", search.PlaceholderText);
        Assert.False(TextVisible(panel, "UI.Roles.BackToMods"));
        Assert.All(All<ComboBox>(panel), c => Assert.False(c.IsEffectivelyVisible));
        Assert.Equal("UI.Roles.SidebarCount|2", vm.RoleModsCountLabel);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelA_EmptyData_ShowsEmptyStateWithRetryAndNoList()
    {
        var (vm, panel, window) = await OpenAsync("""{"data":[]}""");

        Assert.False(vm.IsRolesLoadError);
        Assert.True(vm.ShowRoleModsEmptyState);
        Assert.True(TextVisible(panel, "UI.Roles.EmptyMods"));
        Assert.True(TextVisible(panel, "UI.Roles.EmptyModsHint"));
        Assert.Single(VisibleButtons(panel, vm.RetryRolesLoadCommand));
        Assert.False(ModsList(panel).IsEffectivelyVisible);
        Assert.False(TextVisible(panel, "UI.Roles.LoadError"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelA_Search_FiltersModsByName()
    {
        var (vm, panel, window) = await OpenAsync();

        vm.BrowserSearchText = "bet";
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal(new[] { "Beta" }, vm.RoleMods.Select(g => g.Name).ToArray());
        Assert.Equal(1, ModsList(panel).ItemCount);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelA_SearchWithoutMatch_ShowsNoResultsAndClearRestoresList()
    {
        var (vm, panel, window) = await OpenAsync();

        vm.BrowserSearchText = "zzz";
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.ShowRoleModsNoResults);
        Assert.False(ModsList(panel).IsEffectivelyVisible);
        Assert.True(TextVisible(panel, "UI.Roles.NoResults"));
        // Poziom A nie ma stanu pustego, tylko brak wyników z akcją czyszczenia filtrów.
        Assert.False(TextVisible(panel, "UI.Roles.EmptyMods"));

        Run(Assert.Single(VisibleButtons(panel, vm.ClearRoleFiltersCommand)).Command!);

        Assert.Equal(string.Empty, vm.BrowserSearchText);
        Assert.False(vm.ShowRoleModsNoResults);
        Assert.Equal(2, vm.RoleMods.Count);
        Assert.True(ModsList(panel).IsEffectivelyVisible);
        window.Close();
    }

    // ---------- nawigacja A -> B -> A ----------

    [AvaloniaFact]
    public async Task SelectMod_OpensLevelBWithThatModsRoles()
    {
        var (vm, panel, window) = await OpenAsync();

        OpenAlpha(vm);
        window.UpdateLayout();

        Assert.Equal(AlphaId, vm.SelectedRoleModId);
        Assert.True(vm.IsRoleRolesLevelVisible);
        Assert.False(vm.IsRoleModsLevelVisible);
        Assert.False(ModsList(panel).IsEffectivelyVisible);
        Assert.True(RolesList(panel).IsEffectivelyVisible);
        Assert.Equal(new[] { "Sheriff", "Jester", "Bait", "Ghost" }, Names(vm.ModRoles));
        Assert.Equal(4, RolesList(panel).ItemCount);
        Assert.True(TextVisible(panel, "UI.Roles.BackToMods"));
        Assert.Equal("UI.Roles.SearchRolesPlaceholder", All<TextBox>(panel).Single(t => t.IsEffectivelyVisible).PlaceholderText);
        Assert.Equal("Alpha", vm.SelectedRoleModName);
        Assert.True(TextVisible(panel, "Alpha"));
        Assert.Equal("UI.Roles.RoleCountFew|4", vm.RolesLevelBSubtitle);
        Assert.True(TextVisible(panel, "UI.Roles.RoleCountFew|4"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task SelectMod_LegacyModIdRoleIsListedUnderItsMod()
    {
        var (vm, _, window) = await OpenAsync();

        Run(vm.SelectRoleModCommand, vm.RoleMods.Single(g => g.ModId == BetaId));

        Assert.Equal(new[] { "Phantom", "Medic" }, Names(vm.ModRoles));
        // Beta nie ma wpisu w katalogu, więc nie ma przejścia do Katalogu.
        Assert.False(vm.CanShowRoleModInCatalog);
        window.Close();
    }

    [AvaloniaFact]
    public async Task RoleRow_ShowsNameTypeBadgeAndCategoryDot()
    {
        var (vm, panel, window) = await OpenAsync();

        OpenAlpha(vm);
        window.UpdateLayout();

        var titles = All<TextBlock>(RolesList(panel)).Where(t => t.Classes.Contains("catalog-row-title")).Select(t => t.Text).ToArray();
        Assert.Equal(new[] { "Sheriff", "Jester", "Bait", "Ghost" }, titles);
        var badges = All<TextBlock>(RolesList(panel)).Where(t => t.Classes.Contains("catalog-row-badge-text")).Select(t => t.Text).ToArray();
        Assert.Equal(new[] { "Role", "Role", "Modifier" }, badges.Where(b => b.Length > 0).ToArray());
        Assert.Equal(3, All<TextBlock>(RolesList(panel)).Count(t => t.Classes.Contains("catalog-row-badge-text") && t.IsEffectivelyVisible)); // Ghost nie ma typu: plakietka schowana
        var dots = All<Ellipse>(RolesList(panel)).Select(e => e.Tag).ToArray();
        Assert.Equal(new object[] { "Crewmate", "Neutral", "Crewmate", "Crewmate" }, dots);
        window.Close();
    }

    [AvaloniaFact]
    public async Task BackButton_ReturnsToLevelAAndClearsSearchAndSelection()
    {
        var (vm, panel, window) = await OpenAsync();
        OpenAlpha(vm);
        vm.BrowserSearchText = "sher";
        vm.SelectedRoleItem = vm.ModRoles.Single();
        Dispatcher.UIThread.RunJobs();

        Press(ButtonFor(panel, vm.BackToRoleModsCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.Null(vm.SelectedRoleModId);
        Assert.Null(vm.SelectedRoleItem);
        Assert.Equal(string.Empty, vm.BrowserSearchText);
        Assert.True(vm.IsRoleModsLevelVisible);
        Assert.Equal(2, vm.RoleMods.Count);
        Assert.True(ModsList(panel).IsEffectivelyVisible);
        Assert.False(RolesList(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OpeningMod_ClearsSearchTypedOnLevelA()
    {
        var (vm, _, window) = await OpenAsync();
        vm.BrowserSearchText = "alp";
        Dispatcher.UIThread.RunJobs();

        OpenAlpha(vm);

        Assert.Equal(string.Empty, vm.BrowserSearchText);
        Assert.Equal(4, vm.ModRoles.Count);
        window.Close();
    }

    // ---------- filtry poziomu B ----------

    [AvaloniaFact]
    public async Task LevelB_FilterOptions_AreLabelledAndStartOnAll()
    {
        var (vm, panel, window) = await OpenAsync();
        OpenAlpha(vm);
        window.UpdateLayout();

        var category = Combo(panel, "UI.Roles.FilterCategory");
        var type = Combo(panel, "UI.Roles.FilterType");
        Assert.True(category.IsEffectivelyVisible);
        Assert.True(type.IsEffectivelyVisible);
        Assert.Equal(new[] { "All", "Crewmate", "Impostor", "Neutral", "Modifier" }, vm.RoleCategoryOptions.Select(o => o.Value).ToArray());
        Assert.Equal(new[] { "All", "Role", "Modifier" }, vm.RoleTypeOptions.Select(o => o.Value).ToArray());
        Assert.Equal("UI.Roles.AllCategories", vm.SelectedRoleCategoryOption!.Label);
        Assert.Same(vm.SelectedRoleCategoryOption, category.SelectedItem);
        Assert.Same(vm.SelectedRoleTypeOption, type.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelB_CategoryFilterFromCombo_NarrowsListAndShowsXOfYSubtitle()
    {
        var (vm, panel, window) = await OpenAsync();
        OpenAlpha(vm);
        window.UpdateLayout();

        Combo(panel, "UI.Roles.FilterCategory").SelectedItem = vm.RoleCategoryOptions.Single(o => o.Value == "Crewmate");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal(new[] { "Sheriff", "Bait", "Ghost" }, Names(vm.ModRoles));
        Assert.Equal(3, RolesList(panel).ItemCount);
        Assert.Equal("UI.Roles.ModRoleCount|3,4", vm.RolesLevelBSubtitle);
        Assert.True(TextVisible(panel, "UI.Roles.ModRoleCount|3,4"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelB_TypeFilter_NarrowsByApiValueAndIgnoresRolesWithoutType()
    {
        var (vm, _, window) = await OpenAsync();
        OpenAlpha(vm);

        vm.SelectedRoleTypeOption = vm.RoleTypeOptions.Single(o => o.Value == "Modifier");
        Assert.Equal(new[] { "Bait" }, Names(vm.ModRoles));

        vm.SelectedRoleTypeOption = vm.RoleTypeOptions.Single(o => o.Value == "Role");
        Assert.Equal(new[] { "Sheriff", "Jester" }, Names(vm.ModRoles));
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelB_CategoryAndTypeFilters_Combine()
    {
        var (vm, _, window) = await OpenAsync();
        OpenAlpha(vm);

        vm.SelectedRoleCategoryOption = vm.RoleCategoryOptions.Single(o => o.Value == "Crewmate");
        vm.SelectedRoleTypeOption = vm.RoleTypeOptions.Single(o => o.Value == "Role");

        Assert.Equal(new[] { "Sheriff" }, Names(vm.ModRoles));
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelB_Search_MatchesNameDescriptionAndAbilities()
    {
        var (vm, _, window) = await OpenAsync();
        OpenAlpha(vm);

        vm.BrowserSearchText = "jester";
        Assert.Equal(new[] { "Jester" }, Names(vm.ModRoles));

        vm.BrowserSearchText = "przynęta";
        Assert.Equal(new[] { "Bait" }, Names(vm.ModRoles));

        vm.BrowserSearchText = "wskazanego";
        Assert.Equal(new[] { "Sheriff" }, Names(vm.ModRoles));

        vm.BrowserSearchText = "RELOAD";
        Assert.Equal(new[] { "Sheriff" }, Names(vm.ModRoles));
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelB_NoMatch_ShowsNoResultsAndClearFiltersResetsEverything()
    {
        var (vm, panel, window) = await OpenAsync();
        OpenAlpha(vm);
        vm.SelectedRoleCategoryOption = vm.RoleCategoryOptions.Single(o => o.Value == "Impostor");
        vm.BrowserSearchText = "sheriff";
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.True(vm.ShowModRolesNoResults);
        Assert.False(RolesList(panel).IsEffectivelyVisible);
        Assert.True(TextVisible(panel, "UI.Roles.NoResults"));
        Assert.False(TextVisible(panel, "UI.Roles.EmptyRoles"));

        Run(Assert.Single(VisibleButtons(panel, vm.ClearRoleFiltersCommand)).Command!);
        window.UpdateLayout();

        Assert.Equal(string.Empty, vm.BrowserSearchText);
        Assert.Equal("All", vm.SelectedRoleCategoryOption!.Value);
        Assert.Equal("All", vm.SelectedRoleTypeOption!.Value);
        Assert.Equal(4, vm.ModRoles.Count);
        Assert.True(RolesList(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LevelB_FilterDropsSelectedRoleThatNoLongerMatches_AndKeepsOneThatStillDoes()
    {
        var (vm, _, window) = await OpenAsync();
        OpenAlpha(vm);
        vm.SelectedRoleItem = vm.ModRoles.Single(r => r.Name == "Sheriff");

        vm.SelectedRoleCategoryOption = vm.RoleCategoryOptions.Single(o => o.Value == "Crewmate");
        Assert.Equal("Sheriff", vm.SelectedRoleItem?.Name);

        vm.SelectedRoleCategoryOption = vm.RoleCategoryOptions.Single(o => o.Value == "Neutral");
        Assert.Null(vm.SelectedRoleItem);
        window.Close();
    }

    // ---------- szuflada ----------

    [AvaloniaFact]
    public async Task SelectingRoleInList_OpensDetailsAndCloseCommandClosesThem()
    {
        var (vm, panel, window) = await OpenAsync();
        OpenAlpha(vm);
        window.UpdateLayout();
        Assert.False(vm.IsRolePanelVisible);

        RolesList(panel).SelectedItem = vm.ModRoles.Single(r => r.Name == "Bait");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Bait", vm.SelectedRoleItem?.Name);
        Assert.True(vm.IsRolePanelVisible);

        var drawer = new RoleDetailDrawer { DataContext = vm };
        var drawerWindow = Host(drawer);
        Assert.True(TextVisible(drawer, "Bait"));
        Press(ButtonFor(drawer, vm.CloseRoleDetailCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.Null(vm.SelectedRoleItem);
        Assert.False(vm.IsRolePanelVisible);
        drawerWindow.Close();
        window.Close();
    }

    private async Task<(MainWindowViewModel Vm, RoleDetailDrawer Drawer, Window Window)> OpenDrawerAsync(int modId, string role)
    {
        var (vm, _, window) = await OpenAsync();
        Run(vm.SelectRoleModCommand, vm.RoleMods.Single(g => g.ModId == modId));
        vm.SelectedRoleItem = vm.ModRoles.Single(r => r.Name == role);
        var drawer = new RoleDetailDrawer { DataContext = vm };
        var drawerWindow = Host(drawer);
        Dispatcher.UIThread.RunJobs();
        window.Close();
        return (vm, drawer, drawerWindow);
    }

    [AvaloniaFact]
    public async Task Drawer_RoleWithDescriptionAndAbilities_ShowsAllSections()
    {
        var (vm, drawer, window) = await OpenDrawerAsync(AlphaId, "Sheriff");

        Assert.True(TextVisible(drawer, "Sheriff"));
        Assert.True(TextVisible(drawer, "Crewmate"));
        Assert.True(TextVisible(drawer, "Role"));
        Assert.True(TextVisible(drawer, "UI.Roles.DescriptionHeader"));
        Assert.True(TextVisible(drawer, "Strzela do podejrzanych"));
        Assert.True(TextVisible(drawer, "UI.Roles.AbilitiesHeader"));
        Assert.True(TextVisible(drawer, "Shoot"));
        Assert.True(TextVisible(drawer, "Zabija wskazanego gracza"));
        Assert.True(TextVisible(drawer, "Reload"));
        Assert.False(TextVisible(drawer, "UI.Roles.DetailsEmpty"));
        Assert.True(TextVisible(drawer, "UI.Roles.ModHeader"));
        Assert.True(TextVisible(drawer, "Alpha"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_AbilityWithoutDescription_HidesItsDescriptionLine()
    {
        var (_, drawer, window) = await OpenDrawerAsync(AlphaId, "Sheriff");

        // Dwie zdolności, ale tylko jedna ma opis: pusty TextBlock opisu jest schowany.
        var abilityDescriptions = All<TextBlock>(drawer)
            .Where(t => t.DataContext is Ability).Where(t => t.FontSize == 12).ToList();
        Assert.Equal(2, abilityDescriptions.Count);
        Assert.Equal(1, abilityDescriptions.Count(t => t.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_RoleWithoutDescriptionAndAbilities_ShowsDetailsEmptyHint()
    {
        var (_, drawer, window) = await OpenDrawerAsync(AlphaId, "Jester");

        Assert.False(TextVisible(drawer, "UI.Roles.DescriptionHeader"));
        Assert.False(TextVisible(drawer, "UI.Roles.AbilitiesHeader"));
        Assert.True(TextVisible(drawer, "UI.Roles.DetailsEmpty"));
        Assert.True(TextVisible(drawer, "Neutral"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_RoleWithDescriptionOnly_HidesAbilitiesAndHint()
    {
        var (_, drawer, window) = await OpenDrawerAsync(AlphaId, "Bait");

        Assert.True(TextVisible(drawer, "UI.Roles.DescriptionHeader"));
        Assert.False(TextVisible(drawer, "UI.Roles.AbilitiesHeader"));
        Assert.False(TextVisible(drawer, "UI.Roles.DetailsEmpty"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_RoleWithoutType_HidesTypeChip()
    {
        var (_, drawer, window) = await OpenDrawerAsync(AlphaId, "Ghost");

        var chips = All<Border>(drawer).Where(b => b.Classes.Contains("catalog-detail-chip")).ToList();
        Assert.Equal(2, chips.Count);
        Assert.Equal(1, chips.Count(c => c.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_CategoryDotUsesNormalizedKeyButChipKeepsRawApiText()
    {
        var (_, drawer, window) = await OpenDrawerAsync(BetaId, "Phantom");

        Assert.Equal("Impostor", All<Ellipse>(drawer).Single(e => e.Classes.Contains("role-category-dot")).Tag);
        Assert.True(TextVisible(drawer, "IMPOSTOR"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_ModInCatalog_OffersShowInCatalogAndItSwitchesTab()
    {
        var (vm, drawer, window) = await OpenDrawerAsync(AlphaId, "Sheriff");

        var button = Assert.Single(VisibleButtons(drawer, vm.ShowRoleModInCatalogCommand));
        Press(button);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsCatalogTab);
        Assert.Equal("Alpha", vm.SelectedMod?.Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Drawer_ModOutsideCatalog_HidesShowInCatalogButton()
    {
        var (vm, drawer, window) = await OpenDrawerAsync(BetaId, "Phantom");

        Assert.Empty(VisibleButtons(drawer, vm.ShowRoleModInCatalogCommand));
        Assert.True(TextVisible(drawer, "Beta"));
        window.Close();
    }

    // ---------- błąd, ponowienie, cache ----------

    [AvaloniaFact]
    public async Task ApiError_WhenOffline_ShowsErrorStateWithRetryAndHidesEverythingElse()
    {
        Http.Script(RolesPath, () => Json("{}", HttpStatusCode.ServiceUnavailable));
        var (vm, panel, window) = await OpenAsync(rolesBody: null, api: ApiConnectionStatus.Offline);

        Assert.True(vm.IsRolesLoadError);
        Assert.True(TextVisible(panel, "UI.Roles.LoadError"));
        Assert.True(TextVisible(panel, "UI.Roles.LoadErrorHint"));
        Assert.Single(VisibleButtons(panel, vm.RetryRolesLoadCommand));
        Assert.False(ModsList(panel).IsEffectivelyVisible);
        Assert.False(TextVisible(panel, "UI.Roles.EmptyMods"));
        Assert.False(TextVisible(panel, "UI.Tabs.Roles"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ApiError_WhenStatusIsNotOffline_ShowsEmptyStateNotErrorState()
    {
        // Charakteryzacja: o błędzie decyduje znany status offline, a nie odpowiedź 503; przy statusie online pusta
        // lista z awarii wygląda jak "brak modów z rolami" (stąd przycisk ponów także w stanie pustym).
        Http.Script(RolesPath, () => Json("{}", HttpStatusCode.ServiceUnavailable));
        var (vm, panel, window) = await OpenAsync(rolesBody: null, api: ApiConnectionStatus.Online);

        Assert.False(vm.IsRolesLoadError);
        Assert.True(TextVisible(panel, "UI.Roles.EmptyMods"));
        Assert.Single(VisibleButtons(panel, vm.RetryRolesLoadCommand));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Retry_AfterError_RefetchesAndShowsMods()
    {
        Http.Script(RolesPath, () => Json("{}", HttpStatusCode.ServiceUnavailable));
        var (vm, panel, window) = await OpenAsync(rolesBody: null, api: ApiConnectionStatus.Offline);
        Assert.True(vm.IsRolesLoadError);
        Http.Script(RolesPath, () => Json(RolesJson));
        var before = Http.Requests.Count(u => u.AbsolutePath == RolesPath);

        Press(Assert.Single(VisibleButtons(panel, vm.RetryRolesLoadCommand)));
        await WaitUntilAsync(() => !vm.IsRolesLoading && vm.RoleMods.Count > 0, "dane po ponowieniu");
        window.UpdateLayout();

        Assert.False(vm.IsRolesLoadError);
        Assert.False(TextVisible(panel, "UI.Roles.LoadError"));
        Assert.True(ModsList(panel).IsEffectivelyVisible);
        // Ponów czyści cache (błąd nie jest cache'owany, ale pusta lista z 200 byłaby), więc to dokładnie jedno nowe żądanie.
        Assert.Equal(before + 1, Http.Requests.Count(u => u.AbsolutePath == RolesPath));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Retry_FromEmptyState_PicksUpRolesThatAppearedOnServer()
    {
        var (vm, panel, window) = await OpenAsync("""{"data":[]}""");
        Assert.True(vm.ShowRoleModsEmptyState);
        Http.Script(RolesPath, () => Json(RolesJson));

        Press(Assert.Single(VisibleButtons(panel, vm.RetryRolesLoadCommand)));
        await WaitUntilAsync(() => !vm.IsRolesLoading && vm.RoleMods.Count > 0, "dane po ponowieniu");

        Assert.False(vm.ShowRoleModsEmptyState);
        Assert.Equal(2, vm.RoleMods.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Roles_AreFetchedOnceAndReusedWhenTabIsReopened()
    {
        var (vm, _, window) = await OpenAsync();

        vm.ActiveBrowserTab = ModBrowserTab.Catalog;
        Dispatcher.UIThread.RunJobs();
        vm.ActiveBrowserTab = ModBrowserTab.Roles;
        await WaitUntilAsync(() => !vm.IsRolesLoading, "ponowne otwarcie zakładki");

        Assert.Equal(1, Http.Requests.Count(u => u.AbsolutePath == RolesPath));
        Assert.Equal(2, vm.RoleMods.Count);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ReopeningTab_RestoresModLevelAndFilters()
    {
        var (vm, _, window) = await OpenAsync();
        OpenAlpha(vm);
        vm.SelectedRoleCategoryOption = vm.RoleCategoryOptions.Single(o => o.Value == "Crewmate");
        vm.SelectedRoleItem = vm.ModRoles.Single(r => r.Name == "Bait");

        vm.ActiveBrowserTab = ModBrowserTab.Catalog;
        Dispatcher.UIThread.RunJobs();
        vm.ActiveBrowserTab = ModBrowserTab.Roles;
        await WaitUntilAsync(() => !vm.IsRolesLoading, "ponowne otwarcie zakładki");

        Assert.Equal(AlphaId, vm.SelectedRoleModId);
        Assert.Equal("Crewmate", vm.SelectedRoleCategoryOption!.Value);
        Assert.Equal(new[] { "Sheriff", "Bait", "Ghost" }, Names(vm.ModRoles));
        Assert.Equal("Bait", vm.SelectedRoleItem?.Name);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DeepLink_ShowModRoles_WhenTabWasAlreadyLoaded_OpensLevelBOfThatMod()
    {
        var (vm, panel, window) = await OpenAsync();
        vm.ActiveBrowserTab = ModBrowserTab.Catalog;
        Dispatcher.UIThread.RunJobs();

        Run(vm.ShowModRolesCommand, vm.Mods.Single(m => m.Id == AlphaId));
        window.UpdateLayout();

        Assert.True(vm.IsRolesTab);
        Assert.Equal(AlphaId, vm.SelectedRoleModId);
        Assert.True(vm.IsRoleRolesLevelVisible);
        Assert.Equal(4, RolesList(panel).ItemCount);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DeepLink_ShowModRoles_FirstVisitWithRolesAlreadyInServiceCache_LandsOnLevelA()
    {
        // BUG? Cache RolesService jest ciepły już po starcie (sonda HasRoles w katalogu), więc przy pierwszym wejściu w zakładkę
        // Role load kończy się synchronicznie i konsumuje preselekcję (OpenRoleMod), ale zaraz potem RestoreBrowserTabSelection
        // widzi brak pending i ustawia poziom A: deep-link "Pokaż role" nie otwiera roli moda. Działa dopiero przy drugim wejściu
        // (patrz test powyżej). Oczekiwane docelowo: SelectedRoleModId == AlphaId.
        var (vm, _, window) = await OpenAsync(openTab: false);

        Run(vm.ShowModRolesCommand, vm.Mods.Single(m => m.Id == AlphaId));
        await WaitUntilAsync(() => !vm.IsRolesLoading, "koniec ładowania ról");

        Assert.True(vm.IsRolesTab);
        Assert.Null(vm.SelectedRoleModId);
        Assert.True(vm.IsRoleModsLevelVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MegaRolesOfMiraAndMegaExtension_AreListedOnlyUnderMegaExtension()
    {
        const string json = """
        {"data":[
          {"id":1,"name":"[MEGA] Seer","description":"","category":"Crewmate","type":"Role",
           "mods":[{"id":13,"name":"Mira"},{"id":21,"name":"MegaExtension"}],"abilities":[]},
          {"id":2,"name":"Engineer","description":"","category":"Crewmate","type":"Role","mods":[{"id":13,"name":"Mira"}],"abilities":[]}
        ]}
        """;
        var (vm, _, window) = await OpenAsync(json);

        Run(vm.SelectRoleModCommand, vm.RoleMods.Single(g => g.ModId == 13));
        Assert.Equal(new[] { "Engineer" }, Names(vm.ModRoles));
        Run(vm.BackToRoleModsCommand);
        Run(vm.SelectRoleModCommand, vm.RoleMods.Single(g => g.ModId == 21));
        Assert.Equal(new[] { "[MEGA] Seer" }, Names(vm.ModRoles));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AllRequests_StayOnFakeHost()
    {
        var (vm, _, window) = await OpenAsync();
        OpenAlpha(vm);
        await Task.Delay(300); // zadania z konstruktora VM mogą jeszcze wysyłać żądania

        Assert.NotEmpty(Http.Requests);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
