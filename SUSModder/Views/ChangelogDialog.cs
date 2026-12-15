using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using System.Threading.Tasks;
using FluentIcons.Common;
using Avalonia.Layout;
using Avalonia.Media;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    public class ChangelogDialog : ModalDialog
    {
        private readonly ChangelogData _changelogData;
        private readonly ILocalizationService _localizationService;

        private readonly TextBlock VersionDateText = new() { Name = nameof(VersionDateText), Margin = new Thickness(0, 2, 0, 0) };
        private readonly StackPanel SectionsContainer = new() { Name = nameof(SectionsContainer), Spacing = 0 };

        public ChangelogDialog()
            : this(new ChangelogData(), App.GetService<ILocalizationService>())
        {
        }

        public ChangelogDialog(ChangelogData changelogData, ILocalizationService localizationService)
        {
            _changelogData = changelogData ?? throw new ArgumentNullException(nameof(changelogData));
            _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
            VersionDateText.Classes.Add("modal-message");

            Width = 550;
            Height = 480;
            Build(new ModalDialogOptions
            {
                WindowTitle = _localizationService.Get("Changelog.WindowTitle"),
                Icon = Symbol.Info,
                // Tytuł i wersja w jednym bloku nad listą sekcji (jak w dawnym układzie wierszy Grid).
                Body = CreateBody(),
                Padding = new Thickness(24, 40, 24, 24),
                ContentSpacing = 0,
                ContentInGridRows = true,
                PinActionsToBottom = false,
                Buttons = new[]
                {
                    new ModalDialogButton("CloseButton", _localizationService.Get("Changelog.CloseButton"), ModalButtonRole.Primary) { IsDefault = true, IsCancel = true },
                    new ModalDialogButton("GitHubButton", _localizationService.Get("Changelog.GitHubButton"), ModalButtonRole.Secondary) { OnClick = _ => OpenGitHub() }
                }
            });

            PopulateDialog();
        }

        private Grid CreateBody()
        {
            var title = new TextBlock { Text = _localizationService.Get("Changelog.WindowTitle") };
            title.Classes.Add("modal-title");
            var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 16), Children = { title, VersionDateText } };
            // Sekcje changeloga (dodawane dynamicznie z kodu)
            var sections = new ScrollViewer { MaxHeight = 240, Content = SectionsContainer };
            Grid.SetRow(sections, 1);
            return new Grid { RowDefinitions = new RowDefinitions("Auto,Auto"), Children = { header, sections } };
        }

        private void PopulateDialog()
        {
            // Ustaw wersję i datę
            var versionDateKey = "Changelog.VersionDate";
            var versionDateTemplate = _localizationService.Get(versionDateKey);
            VersionDateText.Text = versionDateTemplate
                .Replace("{version}", _changelogData.Version)
                .Replace("{date}", _changelogData.Date);

            // Dodaj sekcje
            foreach (var section in _changelogData.Sections)
            {
                var sectionBorder = CreateSectionElement(section);
                SectionsContainer.Children.Add(sectionBorder);
            }
        }

        private Border CreateSectionElement(ChangelogSection section)
        {
            var border = new Border();
            border.Classes.Add("changelog-section");

            var stackPanel = new StackPanel
            {
                Spacing = 4
            };

            // Tytuł sekcji z ikoną
            if (!string.IsNullOrWhiteSpace(section.Icon) || !string.IsNullOrWhiteSpace(section.Title))
            {
                var titlePanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Margin = new Thickness(0, 0, 0, 6)
                };

                if (!string.IsNullOrWhiteSpace(section.Icon))
                {
                    titlePanel.Children.Add(new TextBlock
                    {
                        Text = section.Icon,
                        FontSize = 16,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                var sectionTitle = ResolveSectionTitle(section);
                if (!string.IsNullOrWhiteSpace(sectionTitle))
                {
                    titlePanel.Children.Add(new TextBlock
                    {
                        Text = sectionTitle,
                        FontSize = 15,
                        FontWeight = FontWeight.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                stackPanel.Children.Add(titlePanel);
            }

            // Lista itemów – używamy pojedynczego TextBlock z "• " prefixem
            // (StackPanel poziomy nie pozwala na TextWrapping, bo daje nieskończoną szerokość)
            foreach (var item in section.Items)
            {
                var bullet = CreateText("•  " + item, 13, "TextSecondaryBrush");
                bullet.TextWrapping = TextWrapping.Wrap;
                bullet.Margin = new Thickness(4, 1, 0, 1);
                stackPanel.Children.Add(bullet);
            }

            border.Child = stackPanel;
            return border;
        }

        /// <summary>
        /// Resolves the section title: uses titleKey if available (localized),
        /// otherwise falls back to the literal title field.
        /// </summary>
        private string ResolveSectionTitle(ChangelogSection section)
        {
            if (!string.IsNullOrWhiteSpace(section.TitleKey))
            {
                var localized = _localizationService.Get(section.TitleKey);
                // Jeśli klucz zwrócił się jako [KEY_NAME], nie znaleziono tłumaczenia
                if (!localized.StartsWith("[") || !localized.EndsWith("]"))
                    return localized;
            }

            return section.Title ?? string.Empty;
        }

        private Task OpenGitHub()
        {
            if (!string.IsNullOrWhiteSpace(_changelogData.GithubUrl))
            {
                Services.Desktop.OpenUrl(_changelogData.GithubUrl);
            }

            Close();
            return Task.CompletedTask;
        }
    }
}
