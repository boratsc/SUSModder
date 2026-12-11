using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;

namespace SUSModder.ViewModels.Helpers;

/// <summary>Neutralne podsumowanie zwróconych wyników kolejki instalacji — bez zgadywania powodów.</summary>
internal static class BulkInstallSummaryRenderer
{
    internal sealed record Message(string Title, string Text);

    internal static Message Build(IReadOnlyList<ModInstallQueueItemResult> results, ILocalizationService loc)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(loc);

        var installed = results.Where(r => r.Success).Select(r => r.ModName).ToList();
        var unconfirmed = results.Where(r => !r.Success).Select(r => r.ModName).ToList();

        var text = loc.GetFormatted(SummaryKey(results.Count), results.Count, installed.Count, unconfirmed.Count);
        if (installed.Count > 0)
            text += "\n\n" + loc.GetFormatted("UI.Bulk.Installed", installed.Count, string.Join(", ", installed));
        if (unconfirmed.Count > 0)
        {
            text += "\n\n" + loc.GetFormatted("UI.Bulk.InstallUnconfirmed", unconfirmed.Count, string.Join(", ", unconfirmed));
            text += "\n" + loc.Get("UI.Bulk.InstallUnconfirmedHint");
        }

        return new Message(loc.Get("UI.Bulk.InstallSummaryTitle"), text);
    }

    // Reguła PL (1 / 2-4 bez nastek / reszta); w EN formy Few i Many brzmią tak samo.
    private static string SummaryKey(int count)
    {
        if (count == 1)
            return "UI.Bulk.InstallSummaryOne";

        var digit = count % 10;
        var teens = count % 100;
        return digit is >= 2 and <= 4 && teens is not (>= 12 and <= 14)
            ? "UI.Bulk.InstallSummaryFew"
            : "UI.Bulk.InstallSummaryMany";
    }
}

/// <summary>Pokazuje podsumowanie dopiero po zakończeniu kolejki; nie dotyka paneli instalacji.</summary>
internal static class BulkInstallSummaryFlow
{
    internal static async Task RunAsync(
        Func<Task<IReadOnlyList<ModInstallQueueItemResult>>> runQueueAsync,
        ILocalizationService loc,
        Func<string, string, Task> showMessageAsync)
    {
        ArgumentNullException.ThrowIfNull(runQueueAsync);
        ArgumentNullException.ThrowIfNull(showMessageAsync);

        var results = await runQueueAsync().ConfigureAwait(false);
        if (results.Count == 0)
            return;

        var summary = BulkInstallSummaryRenderer.Build(results, loc);
        await showMessageAsync(summary.Title, summary.Text).ConfigureAwait(false);
    }
}
