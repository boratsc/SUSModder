using ReactiveUI;

namespace SUSModder.ViewModels;

/// <summary>
/// Wspólna część wiersza katalogu (SUS-51): ModItem (mody i DLL) i ModInstanceItem (zestawy).
/// Tylko to, co w obu klasach znaczy to samo; źródło wersji, stanu i aktualizacji zostaje w klasach pochodnych.
/// Wiersz listy (Views/CatalogRowSummary) binduje się do tego typu.
/// </summary>
public abstract class CatalogRowItem : ReactiveObject
{
    private string? _versionedIconKey;
    private bool _isCheckedForBulk;

    // Presentation-only assignment; never written back through ModItemAdapter to game/catalog data.
    public string? VersionedIconKey
    {
        get => _versionedIconKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _versionedIconKey, value);
            this.RaisePropertyChanged(nameof(IconSourceKey));
        }
    }

    public string IconSourceKey => VersionedIconKey is { } key ? "susmodder-icon:" + key : IconFallbackKey;

    /// <summary>Ikona bez wersjonowanego klucza (PngFileName); klasa pochodna zgłasza IconSourceKey przy jej zmianie.</summary>
    protected abstract string IconFallbackKey { get; }

    public bool IsCheckedForBulk
    {
        get => _isCheckedForBulk;
        set => this.RaiseAndSetIfChanged(ref _isCheckedForBulk, value);
    }

    // Kropki statusu wiersza; klasy pochodne same zgłaszają ich zmiany.
    public abstract bool ShowStatusBusy { get; }
    public abstract bool ShowStatusUpdate { get; }
    public abstract bool ShowStatusInstalled { get; }
    public abstract bool ShowStatusNotInstalled { get; }

    public abstract string? DisplayVersion { get; }
    public abstract string? DisplayAmongVersion { get; }
    public abstract bool HasGameVersionMismatch { get; }

    public bool HasDisplayVersion => DisplayVersion != null;
    public bool ShowInstalledGameVersionDetails => HasGameVersionMismatch;
    public bool ShowRequiredGameVersionDetails => HasGameVersionMismatch;
    public bool ShowGameVersionDetails => !string.IsNullOrWhiteSpace(DisplayAmongVersion);
}
