using SUSModder.Core.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System;
using System.Threading.Tasks;
using FluentIcons.Common;
using SUSModder.Core.Configuration;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels;

namespace SUSModder.Views
{
    /// <summary>
    /// Wczytanie konfiguracji z serwera (ModalDialog, SUS-50): kod wpisany ręcznie albo zapisana konfiguracja.
    /// „Wczytaj” (Enter) aktywne, gdy jest kod albo wybór (<see cref="CanLoad"/>); wynik w <see cref="DialogResult"/>
    /// i <see cref="ResultHash"/>. „Anuluj” (Escape) i zamknięcie = DialogResult false.
    /// Treść (<see cref="LoadServerConfigView"/>) binduje się do właściwości tego dialogu.
    /// </summary>
    public class LoadServerConfigDialog : ModalDialog, INotifyPropertyChanged
    {
        private string _manualHash = "";
        private SavedConfigItem? _selectedConfig;
        private bool _useManualHash = true;

        public string ManualHash
        {
            get => _manualHash;
            set
            {
                _manualHash = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ManualHash)));
                OnCanLoadChanged();
            }
        }

        public SavedConfigItem? SelectedConfig
        {
            get => _selectedConfig;
            set
            {
                _selectedConfig = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedConfig)));
                OnCanLoadChanged();
            }
        }

        public bool UseManualHash
        {
            get => _useManualHash;
            set
            {
                _useManualHash = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UseManualHash)));
                OnCanLoadChanged();
            }
        }

        public ObservableCollection<SavedConfigItem> SavedConfigs { get; } = new();

        public bool CanLoad => UseManualHash ? !string.IsNullOrWhiteSpace(ManualHash) : SelectedConfig != null;

        public string? ResultHash { get; private set; }
        public bool DialogResult { get; private set; }

        public new event PropertyChangedEventHandler? PropertyChanged;

        private readonly Button? _loadButton;

        public LoadServerConfigDialog() : this(ReadSavedConfigs())
        {
        }

        /// <summary>Z podaną listą zapisanych konfiguracji (testy i podgląd, bez bazy).</summary>
        internal LoadServerConfigDialog(IEnumerable<SavedConfigItem> savedConfigs)
        {
            var loc = App.GetService<ILocalizationService>();
            DataContext = this;

            foreach (var config in savedConfigs)
                SavedConfigs.Add(config);

            // Jeśli mamy zapisane konfiguracje, domyślnie wybierz tryb listy
            if (SavedConfigs.Any())
            {
                UseManualHash = false;
                SelectedConfig = SavedConfigs.First();
            }

            Width = 600;
            Height = 640;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Tools.LoadServerConfig.WindowTitle"),
                Icon = Symbol.ArrowDownload,
                Title = loc.Get("Tools.LoadServerConfig.Header"),
                Message = loc.Get("Tools.LoadServerConfig.Subtitle"),
                Body = new LoadServerConfigView(),
                StretchBody = true,
                Padding = new Thickness(24, 32, 24, 20),
                Buttons = new[]
                {
                    new ModalDialogButton("LoadButton", loc.Get("Tools.LoadServerConfig.LoadButton"), ModalButtonRole.Primary) { IsDefault = true, OnClick = _ => Load() },
                    new ModalDialogButton("CancelButton", loc.Get("Tools.LoadServerConfig.CancelButton"), ModalButtonRole.Secondary) { IsCancel = true, Result = false }
                }
            });
            _loadButton = GetButton("LoadButton");
            _loadButton.MinWidth = 180;
            GetButton("CancelButton").MinWidth = 120;
            OnCanLoadChanged();
        }

        private static List<SavedConfigItem> ReadSavedConfigs()
        {
            var items = new List<SavedConfigItem>();
            try
            {
                // Użyj SQLite przez ConfigManager (z fallback do JSON)
                foreach (var config in ConfigManager.GetTouConfigs())
                {
                    items.Add(new SavedConfigItem
                    {
                        Hash = config.Hash,
                        Date = config.CreatedAt
                    });
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[LoadServerConfigDialog] Błąd wczytywania zapisanych konfiguracji: {ex.Message}");
            }
            return items;
        }

        private void OnCanLoadChanged()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanLoad)));
            if (_loadButton != null)
                _loadButton.IsEnabled = CanLoad;
        }

        private Task Load()
        {
            if (UseManualHash && !string.IsNullOrWhiteSpace(ManualHash))
            {
                ResultHash = ManualHash.Trim();
                DialogResult = true;
                Close(true);
            }
            else if (!UseManualHash && SelectedConfig != null)
            {
                ResultHash = SelectedConfig.Hash;
                DialogResult = true;
                Close(true);
            }
            return Task.CompletedTask;
        }
    }
}
