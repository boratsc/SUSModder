using SUSModder.ViewModels.Helpers;
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Views;

namespace SUSModder.ViewModels;

public partial class MainWindowViewModel
{
    private async Task OpenModChangelogAsync()
    {
        var selectedMod = SelectedMod;
        if (selectedMod == null || selectedMod.Id <= 0)
            return;

        try
        {
            var configuration = _configuration ?? App.GetService<IConfiguration>();

            var diagnosticsOutput = new UIDiagnosticsOutput(message =>
                AppDiagnostics.Write($"[ModChangelog] {message}"));

            var apiClient = new SUSModderApiClient(configuration, diagnosticsOutput);
            var changelogService = new ModChangelogService(apiClient, diagnosticsOutput);

            var lang = _localizationService.CurrentCulture == "en" ? "en" : "pl";
            var viewModel = new ModChangelogViewModel(
                changelogService,
                _localizationService,
                selectedMod.Id,
                selectedMod.Name,
                lang,
                limit: 10);

            var dialog = new ModChangelogDialog(viewModel);

            var mainWindow = GetMainWindow();
            if (mainWindow != null)
            {
                await dialog.ShowDialog(mainWindow);
            }
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[ModChangelog] Failed to open dialog: {ex.Message}");
        }
    }

}
