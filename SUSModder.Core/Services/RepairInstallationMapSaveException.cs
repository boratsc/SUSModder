using System;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Zapis mapy padł dopiero po utworzeniu/aktualizacji wpisu naprawy. Wyjątek niesie ID i katalog tej próby,
    /// dzięki czemu wywołujący może usunąć także częściowy plik mapy, ale tylko we wcześniej pustym celu.
    /// </summary>
    internal sealed class RepairInstallationMapSaveException(ModInstance instance, Exception innerException)
        : Exception(innerException.Message, innerException)
    {
        public ModInstance Instance { get; } = instance;
    }
}
