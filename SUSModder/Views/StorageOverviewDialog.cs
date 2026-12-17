using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels;

namespace SUSModder.Views
{
    /// <summary>
    /// Okno podsumowania miejsca (3.1-08) na ModalDialog (SUS-50). Prezentuje wyłącznie pomiar i klasyfikację:
    /// w tym wydaniu nie ma tu i nie będzie „przycisku czyszczenia”; usuwanie dojdzie
    /// dopiero wraz z certyfikowanym API Core (allowlista + dowód braku aktywnej używania).
    /// Przyciski (Przerwij, Ponów pomiar, Zamknij = Enter) są w treści, bo zależą od stanu pomiaru.
    /// Escape: w trakcie pomiaru przerywa go, poza nim zamyka okno. Zamknięcie zawsze przerywa pomiar.
    /// </summary>
    public class StorageOverviewDialog : ModalDialog
    {
        private readonly StorageOverviewViewModel? _viewModel;
        private TopLevel? _keyRoot;

        /// <summary>Konstruktor projektanta / fallback, bez danych.</summary>
        public StorageOverviewDialog() : this(null)
        {
        }

        public StorageOverviewDialog(StorageOverviewViewModel? viewModel)
        {
            var loc = App.GetService<ILocalizationService>();
            var title = loc.Get("UI.Storage.Overview.Title");
            var body = new StorageOverviewView();

            if (viewModel != null)
            {
                _viewModel = viewModel;
                DataContext = viewModel;
                viewModel.CloseRequested += OnCloseRequested;
                Closed += (_, _) =>
                {
                    viewModel.CloseRequested -= OnCloseRequested;
                    viewModel.CancelMeasurement();
                };
            }

            // Escape z okna, w którym jest treść (okno główne w nakładce albo sam dialog). Tylko gdy treść jest
            // podpięta: dialog przykryty innym dialogiem w nakładce nie reaguje.
            body.AttachedToVisualTree += (_, _) =>
            {
                _keyRoot = TopLevel.GetTopLevel(body);
                _keyRoot?.AddHandler(KeyDownEvent, OnRootKeyDown, RoutingStrategies.Bubble);
            };
            body.DetachedFromVisualTree += (_, _) =>
            {
                _keyRoot?.RemoveHandler(KeyDownEvent, OnRootKeyDown);
                _keyRoot = null;
            };

            AutomationProperties.SetName(this, title);
            ToolTip.SetShowDelay(this, 300);
            Width = 680;
            Height = 660;
            Build(new ModalDialogOptions
            {
                WindowTitle = title,
                Icon = Symbol.HardDrive,
                Title = title,
                Body = body,
                StretchBody = true,
                Padding = new Thickness(24, 32, 24, 20)
            });

            CanResize = true;
            MinWidth = 560;
            MinHeight = 480;
        }

        private void OnCloseRequested(object? sender, EventArgs e)
        {
            Close();
        }

        private void OnRootKeyDown(object? sender, KeyEventArgs e)
        {
            // ESC: przerwany pomiar albo zamknięcie (ścieżka dostępności klawiaturowej).
            if (e.Key != Key.Escape || e.Handled)
                return;

            if (_viewModel?.IsMeasuring == true)
                _viewModel.CancelMeasurement();
            else
                Close();

            e.Handled = true;
        }
    }
}
