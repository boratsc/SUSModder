using SUSModder.Core.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SUSModder.ViewModels;
using SUSModder.Core.Configuration;
using SUSModder.Core.Repositories;
using SUSModder.Services;
using SUSModder.Core.Services.Localization;
using System;
using System.Threading.Tasks;
using System.IO;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia;
using SUSModder.Views;
using Avalonia.Platform.Storage;
using SUSModder.Core.Services;
using System.Linq;
using SUSModder.Core.Utilities;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Authentication;

namespace SUSModder.Views
{
    public partial class AdditionalActionsPanel : UserControl
    {
        private readonly ILocalizationService _localizationService;

        public AdditionalActionsPanel()
        {
            InitializeComponent();
            _localizationService = App.GetService<ILocalizationService>();
            // ModConfigHandler inicjalizuje MainWindowViewModel (jedno miejsce, z pełnym IUserInteraction).
        }

        // Event handlers dla przycisków
        public async void OnSaveLocalConfigClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                // Zapytaj o nazwę konfiguracji
                string? configName = await ShowPromptDialogAsync(
                    _localizationService.Get("Tools.SaveConfigPrompt"),
                    _localizationService.Get("Tools.ConfigNameTitle"));

                // Jeśli użytkownik anulował dialog, nie rób nic
                if (configName == null)
                    return;

                // Wywołaj metodę z podaną nazwą
                ModConfigHandler.SaveLocalConfig(configName);
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Info.Title"),
                    _localizationService.Get("Tools.SaveSuccess"));
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[OnSaveLocalConfigClick] {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.SaveLocalError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        public async void OnLoadLocalConfigClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                // Sprawdź dostępne pliki
                var availableFiles = ModConfigHandler.GetAvailableConfigFiles();

                if (availableFiles.Length == 0)
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("Tools.NoConfigsFound"),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return;
                }

                string? selectedFile = null;

                if (availableFiles.Length == 1)
                {
                    // Jeśli jest tylko jeden plik, użyj go
                    selectedFile = availableFiles[0];
                }
                else
                {
                    // Jeśli jest więcej plików, pokaż dialog wyboru
                    string configDir = Path.Combine(PathSettings.ModsInstallPath, "Konfiguracje");
                    selectedFile = await ShowSelectFileDialogAsync("ZIP files (*.zip)|*.zip", configDir);
                }

                if (!string.IsNullOrWhiteSpace(selectedFile))
                {
                    ModConfigHandler.LoadLocalConfig(selectedFile);
                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Info.Title"),
                        _localizationService.Get("Tools.LoadSuccess"));
                }
            }
            catch (DirectoryNotFoundException ex)
            {
                AppDiagnostics.Write($"[OnLoadLocalConfigClick] {ex}");
                await ShowErrorDialogAsync(_localizationService.Get("Errors.OperationFailed"), _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (FileNotFoundException ex)
            {
                AppDiagnostics.Write($"[OnLoadLocalConfigClick] {ex}");
                await ShowErrorDialogAsync(_localizationService.Get("Errors.OperationFailed"), _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (UnsafeConfigArchiveException ex)
            {
                AppDiagnostics.Write($"[UI] UnsafeConfigArchiveException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.UnsafeConfigArchive"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (InvalidDataException ex)
            {
                AppDiagnostics.Write($"[UI] InvalidDataException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.CorruptConfigArchive"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[OnLoadLocalConfigClick] {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.LoadLocalError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        public async void OnSaveServerConfigClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                AppDiagnostics.Write("[UI] Rozpoczynam zapisywanie konfiguracji na serwerze...");

                // Wywołaj metodę która zwraca hash
                string hash = await ModConfigHandler.SaveServerConfigAsync();

                AppDiagnostics.Write($"[UI] Zapisywanie zakończone sukcesem, hash: {hash}");

                // Pokaż dialog z hashem
                var hashDialog = new HashDisplayDialog(hash);
                var mainWindow = GetMainWindow();

                if (mainWindow != null)
                {
                    await hashDialog.ShowDialog(mainWindow);
                }
            }
            catch (FileNotFoundException ex)
            {
                AppDiagnostics.Write($"[UI] FileNotFoundException: {ex.Message}");
                await ShowErrorDialogAsync(_localizationService.Get("Errors.OperationFailed"), _localizationService.Get("Errors.FileNotFound"));
            }
            catch (InvalidOperationException ex)
            {
                AppDiagnostics.Write($"[UI] InvalidOperationException: {ex.Message}");
                await ShowErrorDialogAsync(_localizationService.Get("Errors.OperationFailed"), _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (HttpRequestException ex)
            {
                AppDiagnostics.Write($"[UI] HttpRequestException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.NetworkError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (TimeoutException ex)
            {
                AppDiagnostics.Write($"[UI] TimeoutException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.TimeoutError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UI] Exception: {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.UnexpectedError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        public async void OnLoadServerConfigClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            try
            {
                AppDiagnostics.Write("[UI] Otwieranie dialogu wczytywania konfiguracji...");

                // Pokaż dialog wyboru hash
                var loadDialog = new LoadServerConfigDialog();
                var mainWindow = GetMainWindow();

                if (mainWindow != null)
                {
                    await loadDialog.ShowDialog(mainWindow);

                    if (loadDialog.DialogResult && !string.IsNullOrWhiteSpace(loadDialog.ResultHash))
                    {
                        AppDiagnostics.Write($"[UI] Rozpoczynam wczytywanie konfiguracji, hash: {loadDialog.ResultHash}");

                        // Wywołaj metodę wczytywania z hash
                        await ModConfigHandler.LoadServerConfigAsync(loadDialog.ResultHash);

                        AppDiagnostics.Write("[UI] Konfiguracja wczytana pomyślnie");

                        // Pokaż komunikat sukcesu - musimy ponownie pobrać okno bo mogło się zmienić
                        await ShowMessageAsync(
                            _localizationService?.Get("Dialogs.Info.Title") ?? "Info",
                            _localizationService?.Get("Tools.ServerLoadSuccess") ?? "Configuration loaded successfully");
                    }
                }
            }
            catch (ArgumentException ex)
            {
                AppDiagnostics.Write($"[UI] ArgumentException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.InvalidConfigCode"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (UnsafeConfigArchiveException ex)
            {
                AppDiagnostics.Write($"[UI] UnsafeConfigArchiveException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.UnsafeConfigArchive"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (InvalidDataException ex)
            {
                AppDiagnostics.Write($"[UI] InvalidDataException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.CorruptConfigArchive"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (InvalidOperationException ex)
            {
                AppDiagnostics.Write($"[UI] InvalidOperationException: {ex.Message}");
                await ShowErrorDialogAsync(_localizationService.Get("Errors.OperationFailed"), _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (HttpRequestException ex)
            {
                AppDiagnostics.Write($"[UI] HttpRequestException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.NetworkError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (TimeoutException ex)
            {
                AppDiagnostics.Write($"[UI] TimeoutException: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.TimeoutError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UI] Exception: {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.UnexpectedError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }


        public async void OnLoadLocalTxtConfigClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                // Pokaż dialog wyboru pliku TXT
                var selectedFile = await ShowSelectFileDialogAsync("TXT files (*.txt)|*.txt", "");

                if (!string.IsNullOrWhiteSpace(selectedFile))
                {
                    ModConfigHandler.LoadLocalTxtConfig(selectedFile);
                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Info.Title"),
                        _localizationService.Get("Tools.LoadTxtSuccess"));
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[OnLoadLocalTxtConfigClick] {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.LoadTxtError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        public async void OnChangePresetNamesClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            try
            {
                AppDiagnostics.Write("[UI] Otwieranie dialogu zmiany nazw presetów...");

                var changeNamesDialog = new ChangePresetNamesDialog();
                var mainWindow = GetMainWindow();

                if (mainWindow != null)
                {
                    await changeNamesDialog.ShowDialog(mainWindow);

                    if (changeNamesDialog.DialogResult)
                    {
                        AppDiagnostics.Write("[UI] Dialog zamknięty z sukcesem");
                        // Dialog już pokazał swoje komunikaty o sukcesie/błędach
                    }
                    else
                    {
                        AppDiagnostics.Write("[UI] Dialog anulowany przez użytkownika");
                    }
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UI] Exception w OnChangePresetNamesClick: {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.UnexpectedError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }


        public async void OnLobbySetClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new LobbySetDialog();
                var mainWindow = GetMainWindow();

                if (mainWindow != null)
                {
                    await dialog.ShowDialog(mainWindow);
                    if (dialog.DialogResult)
                    {
                        await ShowMessageAsync(
                            _localizationService.Get("Dialogs.Info.Title"),
                            _localizationService.GetFormatted("Tools.LobbySetSuccess", dialog.PlayerCount));
                    }
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[OnLobbySetClick] {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Tools.LobbySetError"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        // Pomocnicze metody dla UserInteractionService
        private Task<bool> ShowConfirmDialogAsync(string message, string title) =>
            DialogHost.ShowConfirmAsync(DataContext as MainWindowViewModel, GetMainWindow(), title, message);

        private Task ShowMessageAsync(string title, string message) =>
            DialogHost.ShowMessageAsync(DataContext as MainWindowViewModel, GetMainWindow(), title, message);

        private Task ShowErrorDialogAsync(string message, string title) => ShowMessageAsync(title, message);

        private Task<string?> ShowPromptDialogAsync(string message, string title) =>
            DialogHost.ShowPromptAsync(DataContext as MainWindowViewModel, GetMainWindow(), title, message);

        private async Task<string?> ShowSelectFileDialogAsync(string filter, string initialDirectory)
        {
            try
            {
                var mainWindow = GetMainWindow();
                if (mainWindow?.StorageProvider == null)
                    return null;

                // Przygotuj filtry na podstawie parametru filter
                var fileTypeFilters = new List<Avalonia.Platform.Storage.FilePickerFileType>();

                if (!string.IsNullOrEmpty(filter))
                {
                    if (filter.Contains("*.zip"))
                    {
                        fileTypeFilters.Add(new Avalonia.Platform.Storage.FilePickerFileType("ZIP files")
                        {
                            Patterns = new[] { "*.zip" }
                        });
                    }
                    else if (filter.Contains("*.txt"))
                    {
                        fileTypeFilters.Add(new Avalonia.Platform.Storage.FilePickerFileType("TXT files")
                        {
                            Patterns = new[] { "*.txt" }
                        });
                    }
                }

                // Dodaj opcję "Wszystkie pliki"
                fileTypeFilters.Add(Avalonia.Platform.Storage.FilePickerFileTypes.All);

                var options = new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = _localizationService.Get("Tools.SelectFileTitle"),
                    AllowMultiple = false,
                    FileTypeFilter = fileTypeFilters
                };

                // Ustaw folder początkowy jeśli podano
                if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    var folder = await mainWindow.StorageProvider.TryGetFolderFromPathAsync(initialDirectory);
                    if (folder != null)
                    {
                        options.SuggestedStartLocation = folder;
                    }
                }

                var result = await mainWindow.StorageProvider.OpenFilePickerAsync(options);
                return result?.FirstOrDefault()?.Path.LocalPath;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Error in file dialog: {ex.Message}");
                return null;
            }
        }

        private Window? GetMainWindow()
        {
            return Services.Desktop.GetMainWindow();
        }
    }
}
