using SUSModder.Core.Utilities;

namespace SUSModder.ViewModels.Helpers;

/// <summary>Karta moda dla <see cref="OperationRunner"/>: IsInstalling blokuje akcje, ShowProgress pokazuje pasek.</summary>
internal sealed class ModItemOperationTarget(ModItem mod) : IOperationTarget
{
    // Sama nazwa: ten sam klucz rezerwacji co aktualizacja (TryReserveModOperation).
    public string Key => mod.Name;
    public bool IsBusy => mod.IsInstalling;

    public void SetBusy(bool busy, bool showProgress)
    {
        if (busy)
        {
            mod.IsInstalling = true;
            mod.ShowProgress = showProgress;
            return;
        }

        mod.ShowProgress = false;
        mod.InstallProgress = 0;
        mod.InstallStatusMessage = string.Empty;
        mod.DownloadSpeed = null;
        mod.IsInstalling = false;
    }
}

/// <summary>Wiersz zestawu dla <see cref="OperationRunner"/>. Klucz po InstanceId przetrwa podmianę wiersza przy odświeżeniu listy.</summary>
internal sealed class PackOperationTarget(ModInstanceItem pack) : IOperationTarget
{
    public string Key => "pack:" + pack.InstanceId;
    public bool IsBusy => pack.IsFileOperationRunning;

    public void SetBusy(bool busy, bool showProgress)
    {
        pack.IsBusy = busy;
        pack.Progress = 0;
        pack.StatusMessage = string.Empty;
    }
}
