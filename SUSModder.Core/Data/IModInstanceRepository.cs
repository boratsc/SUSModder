using System.Collections.Generic;
using SUSModder.Core.Models;

namespace SUSModder.Core.Data
{
    /// <summary>
    /// Repozytorium lokalnych instancji modpacków (Moje zestawy).
    /// </summary>
    public interface IModInstanceRepository
    {
        /// <summary>
        /// Wszystkie instancje, także wstrzymane naprawą (do wyszukania wpisu po InstanceId).
        /// </summary>
        List<ModInstance> GetAllInstancesIncludingRepairing();
        List<ModInstance> GetAllInstances();

        /// <summary>
        /// Instancje utworzone jako zestawy (manual / import kodu / klon) — bez legacy z katalogu.
        /// </summary>
        List<ModInstance> GetPackInstances();

        ModInstance? GetInstance(string instanceId);
        List<ModInstance> GetInstancesForBaseMod(int baseModId);
        void AddInstance(ModInstance instance);
        void UpdateInstance(ModInstance instance);

        /// <summary>
        /// Zapis kompensujący po nieudanej operacji: zapisuje wiersz z jego własnym UpdatedAt,
        /// bez stemplowania bieżącego czasu (UpdateInstance by go nadpisał).
        /// </summary>
        void RestoreInstance(ModInstance instance) => UpdateInstance(instance);
        void DeleteInstance(string instanceId);
        void RenameInstance(string instanceId, string displayName);
        void UpdateLastLaunched(string instanceId);

        List<ModInstanceDll> GetDlls(string instanceId);
        long AddDll(ModInstanceDll dll);
        void RemoveDll(long id);

        List<ModInstanceConfig> GetConfigs(string instanceId);
        long AddConfig(ModInstanceConfig config);
        void UpdateConfig(ModInstanceConfig config);
        void DeleteConfig(long id);

        /// <summary>
        /// Wykonuje operacje w jednej transakcji SQLite (commit albo rollback). Zwraca false, gdy operacja zwróciła false.
        /// </summary>
        bool RunInTransaction(Func<bool> action);
    }
}
