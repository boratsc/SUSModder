using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using FluentIcons.Common;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// Pojedyncza pozycja wspólnego podsumowania zbiorczej aktualizacji (3.1-06).
    /// </summary>
    public sealed class BulkUpdateSummaryEntry
    {
        public string ModName { get; init; } = string.Empty;
        public string CurrentVersion { get; init; } = string.Empty;
        public string TargetVersion { get; init; } = string.Empty;
        public string TargetAmongVersion { get; init; } = string.Empty;
        public UpdatePreview? Preview { get; init; }
    }

    /// <summary>
    /// Wspólne podsumowanie zbiorczej aktualizacji: jeden dialog dla całej paczki (ModalDialog, SUS-50).
    ///
    /// Zasada 3.1-06: jedno podsumowanie dla operacji zbiorczej (bez modala na mod),
    /// a po zatwierdzeniu każda pozycja jest instalowana z przypiętą parą
    /// (wersja moda, wersja gry). Brak danych o dodatkach oznaczany jest jako
    /// „brak danych”, nigdy jako potwierdzona zgodność.
    /// </summary>
    public class BulkUpdateSummaryDialog : ModalDialog
    {
        /// <summary>
        /// Klucze podsumowania dodatków. Bez nich dialog pokazuje wyłącznie
        /// mody i wersje, bez tekstu nieprzetłumaczonego.
        /// </summary>
        private static readonly string[] RequiredAddonKeys =
        {
            "Dialogs.UpdateMod.Preview.Addon.Retained",
            "Dialogs.UpdateMod.Preview.Addon.RetainedUnknown",
            "Dialogs.UpdateMod.Preview.Addon.Incompatible",
            "Dialogs.UpdateMod.Preview.Addon.MissingCatalog",
            "Dialogs.UpdateMod.Preview.Addon.CustomFile",
            "Dialogs.UpdateMod.Preview.Addon.Unknown"
        };

        /// <summary>true = „Aktualizuj” (Enter); false = „Anuluj” (Escape) albo zamknięcie okna.</summary>
        public bool Result => ResultValue is true;

        private readonly ILocalizationService _localizationService;

        public BulkUpdateSummaryDialog() : this(Array.Empty<BulkUpdateSummaryEntry>())
        {
        }

        public BulkUpdateSummaryDialog(IReadOnlyList<BulkUpdateSummaryEntry> entries)
        {
            _localizationService = App.GetService<ILocalizationService>();

            var items = entries?.Where(e => e != null).ToList() ?? new List<BulkUpdateSummaryEntry>();

            bool hasWarnings = false;
            var modsList = new StackPanel { Name = "ModsList", Spacing = 12 };
            foreach (var entry in items)
                modsList.Children.Add(CreateModBlock(entry, ref hasWarnings));

            var warning = CreateText(_localizationService.Get("Dialogs.BulkUpdate.Warning"), 12, "DangerBrush", name: "WarningText");
            warning.HorizontalAlignment = HorizontalAlignment.Center;
            warning.TextAlignment = TextAlignment.Center;
            warning.TextWrapping = TextWrapping.Wrap;
            warning.IsVisible = hasWarnings;

            var list = new ScrollViewer
            {
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                MaxHeight = 300,
                Content = modsList
            };

            var title = _localizationService.Get("Dialogs.BulkUpdate.Title");
            Width = 620;
            Height = 640;
            Build(new ModalDialogOptions
            {
                WindowTitle = title,
                Icon = Symbol.ArrowSync,
                Title = title,
                Message = _localizationService.GetFormatted("UI.Bulk.UpdateSelected", items.Count),
                MessageMaxWidth = 540,
                Body = new StackPanel { Spacing = 12, Children = { warning, list } },
                Buttons = new[]
                {
                    new ModalDialogButton("ConfirmButton", _localizationService.Get("Dialogs.UpdateMod.UpdateButton"), ModalButtonRole.Primary) { Result = true, IsDefault = true },
                    new ModalDialogButton("CancelButton", _localizationService.Get("Dialogs.UpdateMod.CancelButton"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
                }
            });
        }

        private Control CreateModBlock(BulkUpdateSummaryEntry entry, ref bool hasWarnings)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10)
            };
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable("ModCardBackgroundBrush"));
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("ModCardBorderBrush"));

            var panel = new StackPanel { Spacing = 4 };

            panel.Children.Add(CreateText(entry.ModName, 13, "TextPrimaryBrush", FontWeight.SemiBold));
            panel.Children.Add(CreateText($"{entry.CurrentVersion} → {entry.TargetVersion}", 12, "TextSecondaryBrush"));

            panel.Children.Add(new TextBlock
            {
                Text = _localizationService.Get("Dialogs.UpdateMod.AmongVersion") + " " +
                    (string.IsNullOrWhiteSpace(entry.TargetAmongVersion)
                        ? _localizationService.Get("Dialogs.UpdateMod.UnknownVersion") : entry.TargetAmongVersion),
                TextWrapping = TextWrapping.Wrap
            });
            var unknown = entry.Preview == null || entry.Preview.ConfigStatus == UpdateConfigStatus.Unknown;
            if (unknown) hasWarnings = true;
            panel.Children.Add(new TextBlock
            {
                Text = _localizationService.Get(unknown
                    ? "Dialogs.UpdateMod.Preview.ConfigUnknown" : "Dialogs.UpdateMod.Preview.ConfigNotGuaranteed"),
                TextWrapping = TextWrapping.Wrap
            });
            if (unknown)
                panel.Children.Add(new TextBlock
                {
                    Text = _localizationService.Get("Dialogs.UpdateMod.Preview.Failed"),
                    TextWrapping = TextWrapping.Wrap
                });

            bool showAddons = HasAddonLocalization();
            if (showAddons && entry.Preview != null)
            {
                foreach (var addon in entry.Preview.Addons)
                {
                    if (addon.RequiresAttention)
                        hasWarnings = true;

                    var addonBlock = CreateText(FormatAddonStatus(addon), 12, addon.RequiresAttention ? "DangerBrush" : "TextSecondaryBrush");
                    addonBlock.TextWrapping = TextWrapping.Wrap;
                    panel.Children.Add(addonBlock);
                }
            }

            border.Child = panel;
            return border;
        }

        private string FormatAddonStatus(UpdateAddonPreview addon)
        {
            string key = addon.Status switch
            {
                UpdateAddonStatus.Retained => "Dialogs.UpdateMod.Preview.Addon.Retained",
                UpdateAddonStatus.RetainedCompatibilityUnknown => "Dialogs.UpdateMod.Preview.Addon.RetainedUnknown",
                UpdateAddonStatus.RetainedIncompatible => "Dialogs.UpdateMod.Preview.Addon.Incompatible",
                UpdateAddonStatus.NotRestoredMissingCatalog => "Dialogs.UpdateMod.Preview.Addon.MissingCatalog",
                UpdateAddonStatus.NotRestoredCustomFile => "Dialogs.UpdateMod.Preview.Addon.CustomFile",
                _ => "Dialogs.UpdateMod.Preview.Addon.Unknown"
            };

            return _localizationService.GetFormatted(key, ViewModels.Helpers.UpdateAddonPresentation.NameWithVersions(addon));
        }

        private bool HasAddonLocalization()
        {
            foreach (var key in RequiredAddonKeys)
            {
                if (!TryGetLocalized(key, out _))
                    return false;
            }

            return true;
        }

        private bool TryGetLocalized(string key, out string value)
        {
            value = _localizationService.Get(key);
            return !string.IsNullOrWhiteSpace(value) && !string.Equals(value, $"[{key}]", StringComparison.Ordinal);
        }
    }
}
