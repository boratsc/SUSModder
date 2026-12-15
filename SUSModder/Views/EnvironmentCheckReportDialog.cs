using SUSModder.Core.Diagnostics;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using FluentIcons.Common;
using SUSModder.Core.Diagnostics.Environment;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.Views;

/// <summary>
/// Raport sprawdzenia środowiska (tylko odczyt) na ModalDialog (SUS-50). Uruchamia probe'y Core w tle po otwarciu,
/// pokazuje postęp, wiersze z akcjami i pozwala ponowić bez nakładania się przebiegów.
/// „Sprawdź ponownie” (aktywne po przebiegu, okno zostaje), „Zamknij” (Escape). Zamknięcie anuluje trwający przebieg.
/// </summary>
public class EnvironmentCheckReportDialog : ModalDialog
{
    private readonly SelfCheckContext _context;
    private readonly ILocalizationService _loc;
    private readonly EnvironmentCheckReportView _view = new();
    private readonly Button _recheckButton;
    private CancellationTokenSource? _cts;
    private bool _running;

    /// <summary>Ostatni raport (null, gdy zamknięto przed wynikiem).</summary>
    public SelfCheckReport? Report { get; private set; }

    /// <summary>Bez kontekstu (projektant): nic nie sprawdza.</summary>
    public EnvironmentCheckReportDialog() : this(null!, App.GetService<ILocalizationService>())
    {
    }

    public EnvironmentCheckReportDialog(SelfCheckContext context, ILocalizationService loc)
    {
        _context = context;
        _loc = loc;

        var title = loc.Get("UI.EnvironmentCheck.Title");
        AutomationProperties.SetName(this, title);
        Width = 760;
        Height = 680;
        Build(new ModalDialogOptions
        {
            WindowTitle = title,
            Icon = Symbol.ShieldCheckmark,
            Title = title,
            Message = loc.Get("UI.EnvironmentCheck.ReadOnlyNote"),
            MessageMaxWidth = 640,
            Body = _view,
            StretchBody = true,
            Padding = new Thickness(24, 32, 24, 20),
            Buttons = new[]
            {
                new ModalDialogButton("RecheckButton", loc.Get("UI.EnvironmentCheck.Recheck"), ModalButtonRole.Secondary) { OnClick = _ => RunChecksAsync() },
                new ModalDialogButton("CloseButton", loc.Get("UI.Buttons.Close"), ModalButtonRole.Primary) { IsCancel = true }
            }
        });
        _recheckButton = GetButton("RecheckButton");
        _recheckButton.IsEnabled = false;
        AutomationProperties.SetName(_recheckButton, loc.Get("UI.EnvironmentCheck.Recheck"));
        AutomationProperties.SetName(GetButton("CloseButton"), loc.Get("UI.Buttons.Close"));

        CanResize = true;
        MinWidth = 560;
        MinHeight = 440;

        Opened += async (_, _) => await RunChecksAsync();
        // Closed, nie Closing: w nakładce dialog nie przechodzi przez Closing okna.
        Closed += (_, _) =>
        {
            try { _cts?.Cancel(); } catch { /* już zakończony */ }
        };
    }

    private async Task RunChecksAsync()
    {
        if (_running || _context is null)
            return;

        _running = true;
        _recheckButton.IsEnabled = false;
        _view.ErrorText.IsVisible = false;
        _view.ProgressPanel.IsVisible = true;
        _cts = new CancellationTokenSource();

        try
        {
            var report = await new EnvironmentSelfCheckService().RunAsync(_context, _cts.Token);
            if (_cts.Token.IsCancellationRequested)
                return; // okno zamknięte w trakcie: nie aktualizujemy martwego UI

            ShowReport(report);
        }
        catch (OperationCanceledException)
        {
            // zamknięcie okna w trakcie sprawdzania
        }
        catch (Exception ex)
        {
            // Neutralny komunikat bez straszenia; techniczny wyjątek tylko do diagnostyki.
            AppDiagnostics.Write($"[EnvironmentCheck] Nie udało się dokończyć sprawdzenia: {ex}");
            _view.ErrorText.Text = _loc.Get("UI.EnvironmentCheck.Error");
            _view.ErrorText.IsVisible = true;
        }
        finally
        {
            _running = false;
            _view.ProgressPanel.IsVisible = false;
            _recheckButton.IsEnabled = true;
            var cts = _cts;
            _cts = null;
            cts?.Dispose();
        }
    }

    /// <summary>Wypełnia widok raportem (problemy na górze, reszta zwinięta); też dla testów i podglądu.</summary>
    internal void ShowReport(SelfCheckReport report)
    {
        Report = report;
        _view.ProgressPanel.IsVisible = false;
        var rows = EnvironmentCheckPresentation.BuildRows(report, _loc, _context?.ModsInstallPath ?? string.Empty);
        _view.ResultsList.ItemsSource = rows.Where(EnvironmentCheckPresentation.NeedsAttention).ToList();
        var rest = rows.Where(r => !EnvironmentCheckPresentation.NeedsAttention(r)).ToList();
        _view.RestList.ItemsSource = rest;
        _view.RestExpander.IsVisible = rest.Count > 0;
        _view.SummaryText.Text = EnvironmentCheckPresentation.BuildSummary(rows, _loc);
        _view.SummaryText.IsVisible = true;
        _view.TimestampText.Text = string.Format(
            _loc.Get("UI.EnvironmentCheck.Timestamp"),
            report.CheckedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
        _view.TimestampText.IsVisible = true;
    }
}
