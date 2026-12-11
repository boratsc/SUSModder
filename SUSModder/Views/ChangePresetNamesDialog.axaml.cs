using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System;
using SUSModder.ViewModels;
using SUSModder.Core.Services.Localization;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace SUSModder.Views
{
    public partial class ChangePresetNamesDialog : Window, INotifyPropertyChanged
    {
        private readonly ILocalizationService _loc;

        public ObservableCollection<PresetFileItem> PresetFiles { get; } = new();

        public bool DialogResult { get; private set; }


        public ChangePresetNamesDialog()
        {
            InitializeComponent();
            _loc = App.GetService<ILocalizationService>();
            DataContext = this;
            LoadPresetFiles();
        }

        private void LoadPresetFiles()
        {
            try
            {
                string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\Innersloth\Among Us");

                if (!Directory.Exists(targetDir))
                {
                    System.Diagnostics.Debug.WriteLine($"[ChangePresetNames] Katalog nie istnieje: {targetDir}");
                    return;
                }

                var txtFiles = Directory.GetFiles(targetDir, "*.txt");
                System.Diagnostics.Debug.WriteLine($"[ChangePresetNames] Znaleziono {txtFiles.Length} plików .txt");

                foreach (var file in txtFiles.OrderBy(f => Path.GetFileNameWithoutExtension(f)))
                {
                    string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(file);

                    PresetFiles.Add(new PresetFileItem
                    {
                        OriginalName = fileNameWithoutExtension,
                        NewName = fileNameWithoutExtension,
                        FullPath = file
                    });
                }

                if (PresetFiles.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("[ChangePresetNames] Brak plików .txt do wyświetlenia");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChangePresetNames] Błąd wczytywania plików: {ex.Message}");
            }
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            try
            {
                var changedFiles = PresetFiles.Where(f => f.HasChanges && !string.IsNullOrWhiteSpace(f.NewName)).ToList();

                if (!changedFiles.Any())
                {
                    // Brak zmian - po prostu zamknij
                    DialogResult = true;
                    Close();
                    return;
                }

                int successCount = 0;
                int errorCount = 0;
                var errors = new List<string>();

                foreach (var fileItem in changedFiles)
                {
                    try
                    {
                        string newFileName = fileItem.NewName.Trim() + ".txt";
                        string targetDir = Path.GetDirectoryName(fileItem.FullPath) ?? "";
                        string newFilePath = Path.Combine(targetDir, newFileName);

                        // Sprawdź czy plik docelowy już istnieje
                        if (File.Exists(newFilePath) && !string.Equals(fileItem.FullPath, newFilePath, StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add(_loc.GetFormatted("ChangePresetNames.ErrorFileExists", newFileName));
                            errorCount++;
                            continue;
                        }

                        // Sprawdź czy nazwa zawiera niedozwolone znaki
                        if (newFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        {
                            errors.Add(_loc.GetFormatted("ChangePresetNames.ErrorInvalidChars", fileItem.NewName));
                            errorCount++;
                            continue;
                        }

                        // Zmień nazwę pliku
                        File.Move(fileItem.FullPath, newFilePath);
                        successCount++;

                        System.Diagnostics.Debug.WriteLine($"[ChangePresetNames] Zmieniono: {fileItem.OriginalName} → {fileItem.NewName}");
                    }
                    catch (Exception ex)
                    {
                        errors.Add(_loc.GetFormatted("ChangePresetNames.ErrorRenameFailed", fileItem.OriginalName, ex.Message));
                        errorCount++;
                        System.Diagnostics.Debug.WriteLine($"[ChangePresetNames] Błąd zmiany nazwy {fileItem.OriginalName}: {ex.Message}");
                    }
                }

                // Pokaż podsumowanie
                await ShowResultSummary(successCount, errorCount, errors);

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ChangePresetNames] Błąd podczas zapisywania: {ex.Message}");
                await ShowErrorDialog(_loc.GetFormatted("ChangePresetNames.SaveFailed", ex.Message));
            }
        }

        /// <summary>Polska reguła liczebników: 1 / 2-4 bez nastek (i bez 12-14) / reszta.</summary>
        private static int PolishPluralForm(int count)
        {
            if (count == 1)
                return 0;
            var digit = count % 10;
            var teens = count % 100;
            if (digit is >= 2 and <= 4 && teens is not (>= 12 and <= 14))
                return 1;
            return 2;
        }

        /// <summary>
        /// Wybiera formę liczebnika dla języka bieżącego. Istnieją tylko pl i en: EN ma 2 formy
        /// (1 / reszta), PL 3 (1 / 2-4 bez nastek / reszta). Wszystkie trzy klucze (One/Few/Many)
        /// są zawsze obecne w obu językach, więc nic nie zależy od fallbacku pojedynczych kluczy.
        /// </summary>
        private static string Plural(ILocalizationService loc, string keyPrefix, int count)
        {
            var suffix = loc.CurrentCulture == "en"
                ? (count == 1 ? "One" : "Many")
                : PolishPluralForm(count) switch { 0 => "One", 1 => "Few", _ => "Many" };
            return loc.GetFormatted($"{keyPrefix}{suffix}", count);
        }

        internal static (string Title, string Message) BuildResultSummary(ILocalizationService loc, int successCount, int errorCount, IReadOnlyList<string> errors)
        {
            var errorList = string.Join("\n", errors);
            var (titleKey, message) = (successCount, errorCount) switch
            {
                (_, 0) => ("ChangePresetNames.SuccessTitle", loc.GetFormatted("ChangePresetNames.SuccessMessage", Plural(loc, "ChangePresetNames.FilesChanged", successCount))),
                (0, _) => ("ChangePresetNames.FailureTitle", loc.GetFormatted("ChangePresetNames.FailureMessage", errorList)),
                _ => ("ChangePresetNames.PartialTitle", loc.GetFormatted("ChangePresetNames.PartialMessage", Plural(loc, "ChangePresetNames.FilesChanged", successCount), Plural(loc, "ChangePresetNames.ErrorsCount", errorCount), errorList))
            };
            return (loc.Get(titleKey), message);
        }

        private async Task ShowResultSummary(int successCount, int errorCount, List<string> errors)
        {
            var (title, message) = BuildResultSummary(_loc, successCount, errorCount, errors);
            var dialog = new MessageDialog(title, message);
            await dialog.ShowDialog(this);
        }

        private async Task ShowErrorDialog(string message)
        {
            var dialog = new MessageDialog(_loc.Get("ChangePresetNames.ErrorTitle"), message);
            await dialog.ShowDialog(this);
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            // Resetuj wszystkie nazwy do oryginalnych
            foreach (var file in PresetFiles)
            {
                file.NewName = file.OriginalName;
            }
        }
    }
}
