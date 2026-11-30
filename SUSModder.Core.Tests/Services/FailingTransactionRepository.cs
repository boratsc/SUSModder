using SUSModder.Core.Data;
using SUSModder.Core.Models;

namespace SUSModder.Core.Tests.Services;

/// <summary>Symuluje awarię zapisu SQLite bez ruszania prawdziwej transakcji.</summary>
internal sealed class FailingTransactionRepository : IModInstanceRepository
{
    private readonly IModInstanceRepository _inner;
    public FailingTransactionRepository(IModInstanceRepository inner) => _inner = inner;

    /// <summary>Od tego wywołania zapisu instancji baza jest zajęta (symulacja crashu w konkretnym miejscu).</summary>
    public int FailWritesFromCall { get; set; } = int.MaxValue;

    /// <summary>Od tego wywołania zapisu configu baza jest zajęta (awaria w środku transakcji przeniesienia).</summary>
    public int FailConfigWritesFromCall { get; set; } = int.MaxValue;

    public bool TransactionsFailed { get; private set; }

    private int _writes;
    private int _configWrites;

    private void CountWrite()
    {
        if (++_writes >= FailWritesFromCall)
        {
            TransactionsFailed = true;
            throw new InvalidOperationException("database is locked");
        }
    }

    public List<ModInstance> GetAllInstances() => _inner.GetAllInstances();
    public List<ModInstance> GetAllInstancesIncludingRepairing() => _inner.GetAllInstancesIncludingRepairing();
    public List<ModInstance> GetPackInstances() => _inner.GetPackInstances();
    public ModInstance? GetInstance(string instanceId) => _inner.GetInstance(instanceId);
    public List<ModInstance> GetInstancesForBaseMod(int baseModId) => _inner.GetInstancesForBaseMod(baseModId);
    public void AddInstance(ModInstance instance) => _inner.AddInstance(instance);

    public void UpdateInstance(ModInstance instance)
    {
        CountWrite();
        _inner.UpdateInstance(instance);
    }

    public void DeleteInstance(string instanceId)
    {
        CountWrite();
        _inner.DeleteInstance(instanceId);
    }
    public void RenameInstance(string instanceId, string displayName) => _inner.RenameInstance(instanceId, displayName);
    public void UpdateLastLaunched(string instanceId) => _inner.UpdateLastLaunched(instanceId);
    public List<ModInstanceDll> GetDlls(string instanceId) => _inner.GetDlls(instanceId);
    public long AddDll(ModInstanceDll dll) => _inner.AddDll(dll);
    public void RemoveDll(long id) => _inner.RemoveDll(id);
    public List<ModInstanceConfig> GetConfigs(string instanceId) => _inner.GetConfigs(instanceId);

    public long AddConfig(ModInstanceConfig config)
    {
        if (++_configWrites >= FailConfigWritesFromCall)
        {
            TransactionsFailed = true;
            // Wyjątek w środku RunInTransaction wycofuje prawdziwą transakcję SQLite (jak zajęta baza).
            throw new InvalidOperationException("database is locked");
        }
        return _inner.AddConfig(config);
    }

    public void UpdateConfig(ModInstanceConfig config) => _inner.UpdateConfig(config);
    public void DeleteConfig(long id) => _inner.DeleteConfig(id);
    public bool RunInTransaction(Func<bool> action) => _inner.RunInTransaction(action);
}