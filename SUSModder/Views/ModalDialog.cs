using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Xaml.Interactivity;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using SUSModder.Behaviors;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>Kolor okręgu ikony nagłówka (klasy modal-icon / success / danger z ModalStyle.axaml).</summary>
    public enum ModalDialogTone { Accent, Success, Danger }

    /// <summary>Rola przycisku = jego klasa: GOLD modal-primary, outlined modal-secondary, DANGER modal-danger.</summary>
    public enum ModalButtonRole { Primary, Secondary, Danger }

    /// <summary>Animacje wejścia: pełne (fade 0.3 s + ikona + treść), sam krótki fade (okna postępu) albo brak.</summary>
    public enum ModalDialogAnimation { Full, FadeOnly, None }

    /// <summary>Przycisk w pasku akcji dialogu.</summary>
    public sealed class ModalDialogButton
    {
        public ModalDialogButton(string name, string text, ModalButtonRole role)
        {
            Name = name;
            Text = text;
            Role = role;
        }

        /// <summary>Nazwa kontrolki (FindControl) - zostaje ta sama co w dawnych oknach axaml.</summary>
        public string Name { get; }
        public string Text { get; }
        public ModalButtonRole Role { get; }

        /// <summary>Wartość wyniku po kliknięciu (<see cref="ModalDialog.ResultValue"/>, też dla ShowDialog&lt;T&gt;).</summary>
        public object? Result { get; init; }

        /// <summary>Enter wywołuje ten przycisk.</summary>
        public bool IsDefault { get; init; }

        /// <summary>Escape wywołuje ten przycisk.</summary>
        public bool IsCancel { get; init; }

        /// <summary>Potrząśnięcie po otwarciu (ShakeOnLoadBehavior, 2 powtórzenia po 0.6 s); null = bez.</summary>
        public double? ShakeIntensity { get; init; }

        /// <summary>Własna obsługa kliknięcia. Gdy ustawiona, okno NIE zamyka się samo (decyduje obsługa).</summary>
        public Func<ModalDialog, Task>? OnClick { get; init; }
    }

    /// <summary>Pole wyboru pod treścią; stan czytaj z <see cref="IsChecked"/> po zamknięciu.</summary>
    public sealed class ModalDialogCheckBox
    {
        public ModalDialogCheckBox(string name, string text, bool isChecked = false)
        {
            Name = name;
            Text = text;
            IsChecked = isChecked;
        }

        public string Name { get; }
        public string Text { get; }
        public bool IsChecked { get; set; }
    }

    /// <summary>
    /// Parametry <see cref="ModalDialog"/>. Wartości domyślne = układ dialogów potwierdzeń z makiety E6
    /// (ikona w okręgu, tytuł, zdanie, treść, przyciski przyklejone do dołu, pełne animacje).
    /// </summary>
    public sealed class ModalDialogOptions
    {
        // --- okno ---
        public string? WindowTitle { get; init; }

        /// <summary>Okno bez paska tytułu z akrylem (dialogi E6). false = zwykła ramka systemowa (SUStatsConfirmDialog).</summary>
        public bool ExtendIntoTitleBar { get; init; } = true;

        public ModalDialogAnimation Animation { get; init; } = ModalDialogAnimation.Full;

        // --- nagłówek ---
        /// <summary><see cref="Symbol"/> (ikona Fluent) albo tekst (np. „✓”); null = bez ikony.</summary>
        public object? Icon { get; init; }

        /// <summary>Rozmiar tekstowej ikony; null = rozmiar ze stylu modal-icon (28).</summary>
        public double? IconFontSize { get; init; }

        public ModalDialogTone Tone { get; init; } = ModalDialogTone.Accent;

        public string? Title { get; init; }

        /// <summary>Nazwa kontrolki tytułu (dawne okna postępu: ModNameText, DllModNameText).</summary>
        public string TitleName { get; init; } = "TitleText";

        public Thickness TitleMargin { get; init; }

        public string? Message { get; init; }
        public double MessageMaxWidth { get; init; } = 380;
        public Thickness MessageMargin { get; init; } = new(0, 0, 0, 4);

        // --- treść (w tej kolejności pod zdaniem) ---
        /// <summary>Dowolna treść własna okna (ostrzeżenie, nazwa, lista...). Nazwane kontrolki da się znaleźć FindControl.</summary>
        public Control? Body { get; init; }

        /// <summary>
        /// Body zajmuje całą wolną wysokość karty (wiersz * zamiast Auto): listy i logi z własnym przewijaniem
        /// rosną razem z oknem. Treść jest wtedy w wierszach Grid (jak <see cref="ContentInGridRows"/>).
        /// </summary>
        public bool StretchBody { get; init; }

        public IReadOnlyList<ModalDialogCheckBox> CheckBoxes { get; init; } = Array.Empty<ModalDialogCheckBox>();

        /// <summary>
        /// Wiersz informacji (np. rozmiar katalogu) liczony w tle po otwarciu: pokazany dopiero, gdy zwróci tekst.
        /// Wyjątek i null = wiersz zostaje ukryty. Kontrolki: SizeInfoBorder / SizeInfoText.
        /// </summary>
        public Func<Task<string?>>? InfoLoader { get; init; }

        public Symbol InfoIcon { get; init; } = Symbol.Info;

        /// <summary>Treść pod zwiniętym „Szczegóły” (Expander.modal-details).</summary>
        public Control? Details { get; init; }

        /// <summary>Pasek postępu (ikona pokazuje procent; <see cref="ModalDialog.SetProgress"/>).</summary>
        public bool ShowProgress { get; init; }

        /// <summary>Szerokość toru paska, z której liczona jest szerokość wypełnienia (dawne stałe 410/440).</summary>
        public double ProgressTrackWidth { get; init; } = 410;

        /// <summary>Treść w ScrollViewer o tej maksymalnej wysokości; null = bez przewijania.</summary>
        public double? ContentMaxHeight { get; init; }

        // --- układ ---
        public Thickness Padding { get; init; } = new(30, 40, 30, 24);
        public double ContentSpacing { get; init; } = 12;

        /// <summary>Treść w wierszach Grid (Auto) zamiast StackPanel - układ dawnych okien postępu i changeloga.</summary>
        public bool ContentInGridRows { get; init; }
        public Thickness ActionsMargin { get; init; } = new(0, 16, 0, 0);

        /// <summary>Przyciski przyklejone do dołu okna (treść zajmuje resztę). false = zaraz pod treścią.</summary>
        public bool PinActionsToBottom { get; init; } = true;

        public IReadOnlyList<ModalDialogButton> Buttons { get; init; } = Array.Empty<ModalDialogButton>();
    }

    /// <summary>
    /// SUS-50: jeden parametryzowany dialog zamiast kilkunastu prawie identycznych okien axaml.
    /// Budowany w kodzie z <see cref="ModalDialogOptions"/>; style i kolory z ModalStyle.axaml (globalnie)
    /// oraz ModalDialogStyle.axaml (animacje, dołączane do okna).
    ///
    /// Nowy dialog: <c>new ModalDialog(new ModalDialogOptions { Title = ..., Buttons = [...] })</c>,
    /// pokaż przez <c>await dialog.ShowDialog(owner)</c> i czytaj <see cref="ResultValue"/>
    /// (albo <c>await dialog.ShowDialog&lt;T&gt;(owner)</c>). Gdy okno ma własne API (typowany wynik, metody postępu),
    /// zrób cienką klasę pochodną, która zbuduje opcje i wywoła <see cref="Build"/> - wzór: UninstallConfirmDialog.
    /// Opis w SKRYPTY/Test/ModalDialog.md.
    /// </summary>
    public class ModalDialog : Window
    {
        private const string StylesUri = "avares://SUSModder/Styles/ModalDialogStyle.axaml";

        private ModalDialogOptions _options = new();

        // Klasy animacji wejścia dodawane dopiero przy pokazaniu jako okno. Dodane w Build uruchamiały animacje
        // od razu (okno jest korzeniem drzewa także przed Show) na zegarze okna, które w nakładce nigdy nie rusza:
        // treść zostawała na klatce 0% (Opacity 0) także po przeniesieniu do nakładki i zdjęciu klas.
        private readonly List<(StyledElement Element, string Class)> _animationClasses = new();
        private TextBlock? _bigPercentText;
        private TextBlock? _percentText;
        private Border? _progressFill;

        /// <summary>Do klas pochodnych: zbuduj opcje i wywołaj <see cref="Build"/>.</summary>
        protected ModalDialog()
        {
        }

        public ModalDialog(ModalDialogOptions options)
        {
            Build(options);
        }

        /// <summary>Nakładka okna głównego, w której dialog jest pokazany (albo czeka w kolejce); null = zwykłe okno.</summary>
        private ModalOverlayHost? _overlayHost;

        /// <summary>Dialog jest otwarty: w nakładce okna głównego albo jako widoczne okno (zamiast IsVisible).</summary>
        public bool IsOpen => _overlayHost != null || IsVisible;

        /// <summary>Dialog pokazany w nakładce okna głównego, nie jako osobne okno.</summary>
        public bool IsInOverlay => _overlayHost != null;

        // ---------- pokazywanie: nakładka w oknie głównym, a bez niej zwykłe okno ----------
        // Metody ukrywają te z Window (new), więc wywołania na typie dialogu (dialog.ShowDialog(owner), Close())
        // trafiają tutaj bez zmian w kodzie wywołującym. Nakładka jest wtedy, gdy właściciel ma ModalOverlayHost
        // (MainWindow) i jest widoczny albo gdy właścicielem jest dialog z nakładki (dialog zagnieżdżony).
        // W pozostałych przypadkach (splash, inne okna, testy bez MainWindow) dialog jest oknem jak dotąd.

        public new Task ShowDialog(Window owner) => ShowDialog<object?>(owner);

        public new async Task<TResult> ShowDialog<TResult>(Window owner)
        {
            var host = OverlayFor(owner, out var nested);
            if (host == null)
            {
                EnableWindowAnimations();
                return await base.ShowDialog<TResult>(owner);
            }

            var result = await OpenInOverlay(host, modal: true, nested);
            return result is TResult typed ? typed : default!;
        }

        /// <summary>Bez czekania na zamknięcie (okna postępu). W nakładce nie blokuje kolejki dialogów.</summary>
        public new void Show(Window owner)
        {
            var host = OverlayFor(owner, out var nested);
            if (host == null)
            {
                EnableWindowAnimations();
                base.Show(owner);
                return;
            }

            _ = OpenInOverlay(host, modal: false, nested);
        }

        public new void Close()
        {
            if (_overlayHost != null)
                _overlayHost.Close(this, null);
            else
                base.Close();
        }

        public new void Close(object? dialogResult)
        {
            if (_overlayHost != null)
                _overlayHost.Close(this, dialogResult);
            else
                base.Close(dialogResult);
        }

        private static ModalOverlayHost? OverlayFor(Window owner, out bool nested)
        {
            nested = owner is ModalDialog { _overlayHost: not null };
            return nested ? ((ModalDialog)owner)._overlayHost : ModalOverlayHost.For(owner);
        }

        private Task<object?> OpenInOverlay(ModalOverlayHost host, bool modal, bool nested)
        {
            if (_overlayHost != null || IsVisible)
                throw new InvalidOperationException("Dialog jest już otwarty.");

            // Treść przechodzi z okna do karty nakładki; nazwy (FindControl) zostają w zakresie nazw okna.
            // W nakładce wejście jak panel sukcesu (sam fade-in-panel): klas animacji okna nie dodajemy wcale.
            var content = (Control)Content!;
            Content = null;

            _overlayHost = host;
            return host.Open(this, content, modal, nested);
        }

        private void EnableWindowAnimations()
        {
            foreach (var (element, cssClass) in _animationClasses)
                element.Classes.Add(cssClass);
            _animationClasses.Clear();
        }

        internal void OnOverlayOpened() => OnOpened(EventArgs.Empty);

        internal void OnOverlayClosed()
        {
            _overlayHost = null;
            OnClosed(EventArgs.Empty);
        }

        /// <summary>Wynik klikniętego przycisku (<see cref="ModalDialogButton.Result"/>); null, gdy okno zamknięto bez wyboru.</summary>
        public object? ResultValue { get; private set; }

        /// <summary>Przycisk po nazwie z <see cref="ModalDialogButton.Name"/>.</summary>
        public Button GetButton(string name) =>
            this.FindControl<Button>(name) ?? throw new ArgumentException($"Brak przycisku {name}", nameof(name));

        protected void Build(ModalDialogOptions options)
        {
            _options = options;
            var loc = App.GetService<ILocalizationService>();

            if (options.WindowTitle != null)
                Title = options.WindowTitle;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            CanResize = false;
            Bind(BackgroundProperty, this.GetResourceObservable("WindowBackgroundBrush"));

            if (options.ExtendIntoTitleBar)
            {
                TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur };
                ExtendClientAreaToDecorationsHint = true;
                // Jak dawne okna axaml: FluentTheme w stylach okna (zasoby motywu Fluent mają tu pierwszeństwo).
                Styles.Add(new FluentTheme());
            }

            if (options.Animation != ModalDialogAnimation.None)
            {
                Styles.Add(new StyleInclude(new Uri(StylesUri)) { Source = new Uri(StylesUri) });
                _animationClasses.Add((this, options.Animation == ModalDialogAnimation.Full ? "modal-fade" : "modal-fade-quick"));
            }

            var animated = options.Animation == ModalDialogAnimation.Full;
            var grid = new Grid
            {
                Margin = options.Padding,
                RowDefinitions = new RowDefinitions(options.PinActionsToBottom ? "Auto,*,Auto" : "Auto,Auto,Auto")
            };

            var icon = CreateIcon(options, animated);
            if (icon != null)
                grid.Children.Add(icon);

            // Siatka zamiast StackPanel tylko tam, gdzie dawne okno układało treść w wierszach Grid
            // (inaczej zaokrąglanie wysokości tekstu przesuwa elementy o 1-2 px).
            Panel content = options.ContentInGridRows || options.StretchBody
                ? new Grid { RowSpacing = options.ContentSpacing }
                : new StackPanel { Spacing = options.ContentSpacing };
            if (animated)
            {
                _animationClasses.Add((content, "content-panel"));
                content.RenderTransform = new TranslateTransform();
            }

            if (options.Title != null)
            {
                var title = new TextBlock { Name = options.TitleName, Text = options.Title, Margin = options.TitleMargin };
                title.Classes.Add("modal-title");
                content.Children.Add(title);
            }

            if (options.Message != null)
            {
                var message = new TextBlock
                {
                    Name = "MessageText",
                    Text = options.Message,
                    MaxWidth = options.MessageMaxWidth,
                    Margin = options.MessageMargin
                };
                message.Classes.Add("modal-message");
                content.Children.Add(message);
            }

            if (options.Body != null)
                content.Children.Add(options.Body);

            foreach (var option in options.CheckBoxes)
            {
                var checkBox = new CheckBox { Name = option.Name, Content = option.Text, IsChecked = option.IsChecked, HorizontalAlignment = HorizontalAlignment.Center };
                checkBox.IsCheckedChanged += (_, _) => option.IsChecked = checkBox.IsChecked == true;
                content.Children.Add(checkBox);
            }

            if (options.InfoLoader != null)
            {
                var (border, text) = CreateInfoRow(options.InfoIcon, "SizeInfoBorder", "SizeInfoText", HorizontalAlignment.Center);
                content.Children.Add(border);
                ShowInfoWhenReady(border, text, options.InfoLoader);
            }

            if (options.Details != null)
                content.Children.Add(CreateDetails(options.Details, loc));

            if (options.ShowProgress)
                content.Children.Add(CreateProgressBar());

            if (content is Grid rows)
            {
                foreach (var child in rows.Children)
                {
                    Grid.SetRow(child, rows.RowDefinitions.Count);
                    rows.RowDefinitions.Add(new RowDefinition(options.StretchBody && child == options.Body ? GridLength.Star : GridLength.Auto));
                }
            }

            Control contentHost = content;
            if (options.ContentMaxHeight is double maxHeight)
            {
                contentHost = new ScrollViewer
                {
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    MaxHeight = maxHeight,
                    Content = content
                };
            }
            Grid.SetRow(contentHost, 1);
            grid.Children.Add(contentHost);

            if (options.Buttons.Count > 0)
            {
                var actions = new StackPanel { Margin = options.ActionsMargin };
                actions.Classes.Add("modal-actions");
                foreach (var spec in options.Buttons)
                    actions.Children.Add(CreateButton(spec));
                Grid.SetRow(actions, 2);
                grid.Children.Add(actions);
            }

            Content = grid;
            RegisterNames();
        }

        /// <summary>Okno postępu: procent w okręgu i pod paskiem oraz szerokość wypełnienia (wątek UI).</summary>
        public void SetProgress(int percent)
        {
            if (_bigPercentText == null || _percentText == null || _progressFill == null)
                throw new InvalidOperationException("Dialog bez ShowProgress.");

            _bigPercentText.Text = $"{percent}%";
            _percentText.Text = $"{percent}%";
            _progressFill.Width = _options.ProgressTrackWidth * percent / 100.0;
        }

        // ---------- klocki do treści okien pochodnych ----------

        /// <summary>Wiersz drugorzędny (Border.modal-info-row) z ikoną i tekstem, ukryty do czasu wypełnienia.</summary>
        public static (Border Border, TextBlock Text) CreateInfoRow(Symbol symbol, string borderName, string textName, HorizontalAlignment alignment)
        {
            var text = new TextBlock { Name = textName, FontSize = 13 };
            text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("TextSecondaryBrush"));
            var glyph = new SymbolIcon { Symbol = symbol, FontSize = 14 };
            glyph.Bind(SymbolIcon.ForegroundProperty, glyph.GetResourceObservable("TextSecondaryBrush"));
            var border = new Border
            {
                Name = borderName,
                HorizontalAlignment = alignment,
                IsVisible = false,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { glyph, text } }
            };
            border.Classes.Add("modal-info-row");
            return (border, text);
        }

        /// <summary>
        /// Liczy tekst wiersza w tle i pokazuje go na wątku UI. Błąd albo null = wiersz zostaje ukryty
        /// (jak w dawnych oknach: brak rozmiaru to nie błąd dla użytkownika).
        /// </summary>
        public static void ShowInfoWhenReady(Border border, TextBlock text, Func<Task<string?>> loader)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var value = await loader().ConfigureAwait(false);
                    if (value == null)
                        return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        text.Text = value;
                        border.IsVisible = true;
                    });
                }
                catch
                {
                    // Jeśli nie można policzyć, po prostu nie pokazujemy info.
                }
            });
        }

        /// <summary>Siatka „etykieta: wartość” w Border.modal-info-row (wersje itp.); wartości tworzy wołający.</summary>
        public static Border CreateValueGrid(params (string Label, TextBlock Value)[] rows)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            for (var i = 0; i < rows.Length; i++)
            {
                // Jeden wiersz = bez definicji wierszy (jak dawne okno NoUpdate), kilka = Auto z odstępem 8.
                if (i > 0)
                    grid.RowDefinitions.Add(new RowDefinition(8, GridUnitType.Pixel));
                if (rows.Length > 1)
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var row = Math.Max(0, grid.RowDefinitions.Count - 1);

                var label = CreateText(rows[i].Label, 13, "TextSecondaryBrush");
                label.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(label, row);
                grid.Children.Add(label);

                var value = rows[i].Value;
                value.HorizontalAlignment = HorizontalAlignment.Right;
                value.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(value, row);
                Grid.SetColumn(value, 1);
                grid.Children.Add(value);
            }

            var border = new Border { Child = grid };
            border.Classes.Add("modal-info-row");
            return border;
        }

        /// <summary>TextBlock z kolorem z zasobu motywu (DynamicResource).</summary>
        public static TextBlock CreateText(string? text, double fontSize, string brushKey, FontWeight weight = FontWeight.Normal, string? name = null)
        {
            var block = new TextBlock { Text = text, FontSize = fontSize, FontWeight = weight };
            if (name != null)
                block.Name = name;
            block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable(brushKey));
            return block;
        }

        /// <summary>Zwinięte „Szczegóły” (Expander.modal-details).</summary>
        public static Expander CreateDetails(Control content, ILocalizationService loc)
        {
            var expander = new Expander { Header = loc.Get("UI.Inspector.Details"), Content = content };
            expander.Classes.Add("modal-details");
            return expander;
        }

        // ---------- budowa ----------

        private Border? CreateIcon(ModalDialogOptions options, bool animated)
        {
            if (options.Icon == null && !options.ShowProgress)
                return null;

            var border = new Border { Margin = new Thickness(0, 0, 0, 16) };
            border.Classes.Add("modal-icon");
            if (options.Tone == ModalDialogTone.Success)
                border.Classes.Add("success");
            else if (options.Tone == ModalDialogTone.Danger)
                border.Classes.Add("danger");
            if (animated)
            {
                _animationClasses.Add((border, "modal-icon-anim"));
                border.RenderTransform = new TranslateTransform();
            }

            if (options.ShowProgress)
            {
                _bigPercentText = new TextBlock { Name = "BigPercentText", Text = "0%", FontSize = 20, FontWeight = FontWeight.Bold };
                border.Child = _bigPercentText;
            }
            else if (options.Icon is Symbol symbol)
            {
                border.Child = new SymbolIcon { Symbol = symbol };
            }
            else
            {
                var glyph = new TextBlock { Text = options.Icon?.ToString(), FontWeight = FontWeight.Bold };
                if (options.IconFontSize is double size)
                    glyph.FontSize = size;
                border.Child = glyph;
            }

            return border;
        }

        private Border CreateProgressBar()
        {
            _percentText = CreateText("0%", 12, "TextSecondaryBrush", FontWeight.SemiBold, "PercentText");
            _percentText.HorizontalAlignment = HorizontalAlignment.Center;

            _progressFill = new Border { Name = "ProgressFill", CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _progressFill.Bind(Border.BackgroundProperty, _progressFill.GetResourceObservable("AccentBrush"));

            var track = new Border { Height = 8, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = _progressFill };
            track.Bind(Border.BackgroundProperty, track.GetResourceObservable("SecondaryBackgroundBrush"));
            track.Bind(Border.BorderBrushProperty, track.GetResourceObservable("ModCardBorderBrush"));
            Grid.SetRow(track, 2);

            var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,8,Auto"), Children = { _percentText, track } };
            var border = new Border { Padding = new Thickness(15, 12), Child = grid };
            border.Classes.Add("modal-info-row");
            return border;
        }

        private Button CreateButton(ModalDialogButton spec)
        {
            var button = new Button { Name = spec.Name, Content = spec.Text, IsDefault = spec.IsDefault, IsCancel = spec.IsCancel };
            button.Classes.Add(spec.Role switch
            {
                ModalButtonRole.Primary => "modal-primary",
                ModalButtonRole.Danger => "modal-danger",
                _ => "modal-secondary"
            });

            if (spec.ShakeIntensity is double intensity)
            {
                button.RenderTransform = new TranslateTransform();
                Interaction.GetBehaviors(button).Add(new ShakeOnLoadBehavior
                {
                    Intensity = intensity,
                    RepeatCount = 2,
                    Delay = TimeSpan.FromMilliseconds(600)
                });
            }

            button.Click += async (_, _) =>
            {
                if (spec.OnClick != null)
                {
                    await spec.OnClick(this);
                    return;
                }

                ResultValue = spec.Result;
                Close(spec.Result);
            };
            return button;
        }

        /// <summary>
        /// Własny zakres nazw okna: FindControl znajduje części szkieletu, przyciski i nazwane kontrolki z Body/Details
        /// (te same nazwy co w dawnych oknach axaml, więc wywołujący i testy ich nie zmieniają).
        /// </summary>
        private void RegisterNames()
        {
            var scope = new NameScope();
            foreach (var control in this.GetLogicalDescendants().OfType<Control>())
            {
                if (!string.IsNullOrEmpty(control.Name) && scope.Find(control.Name) == null)
                    scope.Register(control.Name, control);
            }
            scope.Complete();
            NameScope.SetNameScope(this, scope);
        }
    }
}
