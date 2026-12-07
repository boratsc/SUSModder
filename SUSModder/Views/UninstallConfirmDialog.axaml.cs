using SUSModder.Core.Storage;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System;
using System.IO;
using System.Threading.Tasks;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    public partial class UninstallConfirmDialog : Window
    {
        public bool Result { get; private set; }
        private readonly ILocalizationService _localizationService;

        public UninstallConfirmDialog()
        {
            InitializeComponent();
            _localizationService = App.GetService<ILocalizationService>();
        }

        public UninstallConfirmDialog(string modName, string installPath)
        {
            InitializeComponent();
            _localizationService = App.GetService<ILocalizationService>();
                
            Title = _localizationService.Get("Dialogs.Uninstall.Title");
            TitleText.Text = _localizationService.GetFormatted("Dialogs.Uninstall.MessageWithName", modName);
            MessageText.Text = _localizationService.Get("Dialogs.Confirm.DeleteMessage");

            // Asynchronicznie sprawdź rozmiar katalogu
            _ = LoadDirectorySizeAsync(installPath);
        }

        private async Task LoadDirectorySizeAsync(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return;

            try
            {
                await Task.Run(() =>
                {
                    var size = DirectorySize.GetDirectorySize(path);
                    var sizeText = StorageSizeFormatter.Format(size);

                    Dispatcher.UIThread.Post(() =>
                    {
                        SizeInfoText.Text = _localizationService.GetFormatted("Dialogs.Uninstall.SizeInfo", sizeText);
                        SizeInfoBorder.IsVisible = true;
                    });
                });
            }
            catch
            {
                // Jeśli nie można obliczyć rozmiaru, po prostu nie pokazuj info
            }
        }

        private void ConfirmButton_Click(object? sender, RoutedEventArgs e)
        {
            Result = true;
            Close();
        }

        private void CancelButton_Click(object? sender, RoutedEventArgs e)
        {
            Result = false;
            Close();
        }
    }
}
