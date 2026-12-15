using Avalonia;
using Avalonia.Controls;

namespace SUSModder.Controls;

/// <summary>Wspólna część wiersza katalogu (SUS-51); DataContext: <see cref="ViewModels.CatalogRowItem"/>.</summary>
public partial class CatalogRowSummary : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<CatalogRowSummary, string?>(nameof(Title));

    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<CatalogRowSummary, string?>(nameof(Subtitle));

    public static readonly StyledProperty<string?> BadgeProperty =
        AvaloniaProperty.Register<CatalogRowSummary, string?>(nameof(Badge));

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string? Badge
    {
        get => GetValue(BadgeProperty);
        set => SetValue(BadgeProperty, value);
    }

    public CatalogRowSummary()
    {
        InitializeComponent();
    }
}
