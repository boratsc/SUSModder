using SUSModder.Core.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// E6 / makieta 12: ikona danger + tytuł + zdanie konsekwencji, ostrzeżenie w palecie danger,
    /// łączny rozmiar katalogów do usunięcia (w tle), DANGER reset + outlined „Anuluj”.
    /// </summary>
    public class FactoryResetConfirmDialog : ModalDialog
    {
        private readonly ILocalizationService _localizationService;

        public bool Result => ResultValue is true;

        public FactoryResetConfirmDialog() : this(Array.Empty<string>())
        {
        }

        public FactoryResetConfirmDialog(IReadOnlyList<string> directoriesToDelete)
        {
            _localizationService = App.GetService<ILocalizationService>();
            var loc = _localizationService;
            Width = 500;
            Height = 400;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Tools.FactoryReset.WindowTitle"),
                Icon = Symbol.Warning,
                Tone = ModalDialogTone.Danger,
                Title = loc.Get("Tools.FactoryReset.Title"),
                Message = loc.Get("Tools.FactoryReset.Message"),
                MessageMaxWidth = 420,
                Body = CreateWarning(loc.Get("Tools.FactoryReset.WarningMessage")),
                InfoLoader = () => Task.FromResult(FormatSize(DirectorySize.Measure(directoriesToDelete))),
                Buttons = new[]
                {
                    new ModalDialogButton("ResetButton", loc.Get("Tools.FactoryReset.ResetButton"), ModalButtonRole.Danger) { Result = true, ShakeIntensity = 6 },
                    new ModalDialogButton("CancelButton", loc.Get("Tools.FactoryReset.CancelButton"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
                }
            });
        }

        private string? FormatSize((long Bytes, int Count) size)
        {
            if (size.Bytes <= 0)
                return null;

            return _localizationService.GetFormatted("Tools.FactoryReset.SizeInfo",
                StorageSizeFormatter.Format(size.Bytes), size.Count, GetDirectoryText(size.Count));
        }

        private static Border CreateWarning(string text)
        {
            var icon = new SymbolIcon { Symbol = Symbol.Warning, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
            icon.Bind(SymbolIcon.ForegroundProperty, icon.GetResourceObservable("DangerBrush"));
            var message = ModalDialog.CreateText(text, 13, "DangerBrush", FontWeight.SemiBold);
            message.TextWrapping = TextWrapping.Wrap;
            message.VerticalAlignment = VerticalAlignment.Center;

            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 420,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { icon, message } }
            };
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable("DangerActionSoftBrush"));
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("DangerActionBrush"));
            return border;
        }

        private string GetDirectoryText(int count)
        {
            var currentLanguage = _localizationService.CurrentCulture;

            if (currentLanguage == "pl")
            {
                // Polska forma liczby mnogiej dla "katalog"
                if (count == 1)
                    return _localizationService.Get("Tools.FactoryReset.DirectorySingular");
                else if (count >= 2 && count <= 4)
                    return _localizationService.Get("Tools.FactoryReset.DirectoryPlural2");
                else
                    return _localizationService.Get("Tools.FactoryReset.DirectoryPlural5");
            }
            else
            {
                // Angielska forma liczby mnogiej dla "directory"
                if (count == 1)
                    return _localizationService.Get("Tools.FactoryReset.DirectorySingular");
                else
                    return _localizationService.Get("Tools.FactoryReset.DirectoryPlural");
            }
        }
    }
}
