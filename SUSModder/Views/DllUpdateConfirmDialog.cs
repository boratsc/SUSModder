using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// E6 / makieta 10 (aktualizacja = akcja niedestrukcyjna → GOLD): ikona + tytuł + nazwa DLL + nowa wersja;
    /// lista lokalizacji (mody FULL z wersjami) pod „Szczegóły”.
    /// </summary>
    public class DllUpdateConfirmDialog : ModalDialog
    {
        public bool Result => ResultValue is true;

        public DllUpdateConfirmDialog() : this(new DllUpdateInfo())
        {
        }

        public DllUpdateConfirmDialog(DllUpdateInfo updateInfo)
        {
            var loc = App.GetService<ILocalizationService>();

            var name = CreateText(updateInfo.DllMod.ModName, 16, "AccentBrush", FontWeight.SemiBold, "DllModNameText");
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.TextAlignment = TextAlignment.Center;

            var newVersionLabel = CreateText(loc.Get("DllManager.UpdateConfirm.NewVersionAvailable"), 13, "TextSecondaryBrush");
            newVersionLabel.VerticalAlignment = VerticalAlignment.Center;
            var newVersion = CreateText(updateInfo.NewVersion, 14, "AccentBrush", FontWeight.Bold, "NewVersionText");
            newVersion.VerticalAlignment = VerticalAlignment.Center;
            var newVersionRow = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { newVersionLabel, newVersion } }
            };
            newVersionRow.Classes.Add("modal-info-row");

            var count = updateInfo.LocationUpdates?.Count ?? 0;
            var header = CreateText(loc.Get("DllManager.UpdateConfirm.UpdateInLocations"), 13, "TextPrimaryBrush", FontWeight.SemiBold);
            header.Margin = new Thickness(0, 0, 0, 8);
            var countText = CreateText(
                count == 1
                    ? loc.Get("DllManager.UpdateConfirm.LocationCountSingular")
                    : loc.GetFormatted("DllManager.UpdateConfirm.LocationCount", count),
                12, "TextSecondaryBrush", name: "LocationCountText");
            countText.FontStyle = FontStyle.Italic;
            countText.Margin = new Thickness(0, 8, 0, 0);
            countText.HorizontalAlignment = HorizontalAlignment.Right;

            var locations = new ItemsControl
            {
                Name = "LocationsItemsControl",
                ItemTemplate = new FuncDataTemplate<DllLocationUpdate>((item, _) => CreateLocationRow(item)),
                ItemsSource = updateInfo.LocationUpdates
            };
            var details = new Border
            {
                Margin = new Thickness(0, 8, 0, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        header,
                        new ScrollViewer { MaxHeight = 200, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = locations },
                        countText
                    }
                }
            };
            details.Classes.Add("modal-info-row");

            Width = 600;
            Height = 470;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.GetFormatted("DllManager.UpdateConfirm.WindowTitle", updateInfo.DllMod.ModName),
                Icon = Symbol.ArrowSync,
                Title = loc.Get("DllManager.UpdateConfirm.Title"),
                Body = new StackPanel { Spacing = 12, Children = { name, newVersionRow } },
                Details = details,
                ContentMaxHeight = 300,
                Buttons = new[]
                {
                    new ModalDialogButton("ConfirmButton", loc.Get("DllManager.UpdateConfirm.UpdateAllButton"), ModalButtonRole.Primary) { Result = true, IsDefault = true, ShakeIntensity = 6 },
                    new ModalDialogButton("CancelButton", loc.Get("DllManager.UpdateConfirm.CancelButton"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
                }
            });
        }

        private static Control CreateLocationRow(DllLocationUpdate? item)
        {
            var folder = new SymbolIcon { Symbol = Symbol.Folder, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            folder.Bind(SymbolIcon.ForegroundProperty, folder.GetResourceObservable("TextSecondaryBrush"));

            var modName = CreateText(item?.FullMod.ModName, 13, "TextPrimaryBrush", FontWeight.Medium);
            modName.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(modName, 1);

            var versions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    CreateText(item?.CurrentVersion, 12, "TextSecondaryBrush"),
                    CreateText("→", 12, "AccentBrush"),
                    CreateText(item?.NewVersion, 12, "AccentBrush", FontWeight.SemiBold)
                }
            };
            Grid.SetColumn(versions, 2);

            var row = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { folder, modName, versions } }
            };
            row.Bind(Border.BackgroundProperty, row.GetResourceObservable("SecondaryBackgroundBrush"));
            row.Bind(Border.BorderBrushProperty, row.GetResourceObservable("ModCardBorderBrush"));
            return row;
        }
    }
}
