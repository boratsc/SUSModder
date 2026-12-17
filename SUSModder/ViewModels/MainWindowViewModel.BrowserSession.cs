using System;
using System.Linq;
using ReactiveUI;

namespace SUSModder.ViewModels;

public partial class MainWindowViewModel
{
    private readonly BrowserSessionState _browserSession = new();
    private int _dllBrowserRefreshGeneration;
    public event Action<ModBrowserTab>? BrowserScrollCaptureRequested;
    public event Action<ModBrowserTab, double>? BrowserScrollRestoreRequested;

    public void CaptureBrowserScroll(ModBrowserTab tab, double offset) =>
        _browserSession.For(tab).ScrollOffset = offset;

    private void CaptureBrowserTabState()
    {
        var state = _browserSession.For(ActiveBrowserTab);
        state.Query = BrowserSearchText;
        state.FavoritesOnly = BrowserFavoritesOnly;
        state.ModId = IsCatalogTab ? SelectedMod?.Id : IsDllAddonsTab ? SelectedDllMod?.Id : IsRolesTab ? SelectedRoleModId : null;
        state.InstanceId = IsMyPacksTab ? SelectedPackInstance?.InstanceId : null;
        if (IsRolesTab)
        {
            state.RoleId = SelectedRoleItem?.Role.Id;
            state.RoleCategory = SelectedRoleCategoryOption?.Value;
            state.RoleType = SelectedRoleTypeOption?.Value;
        }
        BrowserScrollCaptureRequested?.Invoke(ActiveBrowserTab);
    }

    private void RestoreBrowserTabFilters()
    {
        var state = _browserSession.For(ActiveBrowserTab);
        _browserSearchText = state.Query;
        _browserFavoritesOnly = state.FavoritesOnly;
        this.RaisePropertyChanged(nameof(BrowserSearchText));
        this.RaisePropertyChanged(nameof(BrowserFavoritesOnly));
        if (IsRolesTab)
        {
            _selectedRoleCategoryOption = RoleCategoryOptions.FirstOrDefault(o => o.Value == state.RoleCategory)
                                        ?? RoleCategoryOptions.FirstOrDefault();
            _selectedRoleTypeOption = RoleTypeOptions.FirstOrDefault(o => o.Value == state.RoleType)
                                      ?? RoleTypeOptions.FirstOrDefault();
            this.RaisePropertyChanged(nameof(SelectedRoleCategoryOption));
            this.RaisePropertyChanged(nameof(SelectedRoleTypeOption));
        }
    }

    private void RestoreBrowserTabSelection()
    {
        var tab = ActiveBrowserTab;
        var state = _browserSession.For(tab);
        if (IsCatalogTab)
            SelectedMod = Mods.FirstOrDefault(m => m.Id == state.ModId);
        else if (IsDllAddonsTab)
            SelectedDllMod = DllMods.FirstOrDefault(m => m.Id == state.ModId);
        else if (IsRolesTab)
            RestoreRolesTabSelection(state);
        else
            SelectedPackInstance = PackInstances.FirstOrDefault(p => p.InstanceId == state.InstanceId);

        BrowserScrollRestoreRequested?.Invoke(tab, state.ScrollOffset);
    }

    /// <summary>E14: przywrócenie poziomu A/B, roli i filtrów; deep-link (pending) wygrywa z przywracaniem.</summary>
    private void RestoreRolesTabSelection(BrowserTabState state)
    {
        if (_roleDeepLinkJustApplied)
        {
            state.ScrollOffset = 0;
            return;
        }

        switch (RolesBrowserProjection.ResolveRolesRestoreAction(
            _pendingRoleModPreselect is int, _rolesLoaded, state.ModId, _roleModsSnapshot))
        {
            case RolesBrowserProjection.RolesRestoreAction.PendingPreselect:
                // E18: świeżo otwarta lista poziomu B nie może dostać scrolla z poprzedniej wizyty (np. poziomu A).
                state.ScrollOffset = 0;
                ApplyPendingRoleModPreselect();
                return;
            case RolesBrowserProjection.RolesRestoreAction.Wait:
                return;
            case RolesBrowserProjection.RolesRestoreAction.OpenSessionMod:
                OpenRoleMod(state.ModId!.Value, clearSearch: false);
                break;
            default: // LevelA
                SelectedRoleModId = null;
                // Load mógł skończyć się poza zakładką — odbuduj listę poziomu A.
                ApplyRolesFilter();
                break;
        }

        SelectedRoleItem = RolesBrowserProjection.ResolveRestoredRoleItem(state.RoleId, ModRoles);
    }

    private void ClearFilteredBrowserSelection()
    {
        if (IsCatalogTab && SelectedMod != null && !Mods.Contains(SelectedMod))
            SelectedMod = null;
        if (IsDllAddonsTab && SelectedDllMod != null && !DllMods.Contains(SelectedDllMod))
            SelectedDllMod = null;
        if (IsMyPacksTab && SelectedPackInstance != null && !PackInstances.Contains(SelectedPackInstance))
            SelectedPackInstance = null;
    }
}
