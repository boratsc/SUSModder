using System;
using System.Collections.Generic;

namespace SUSModder.Core.Utilities
{
    /// <summary>
    /// Rezerwacje modów na czas operacji (instalacja, aktualizacja, odinstalowanie, uruchomienie).
    /// Jedna operacja na mod naraz; zwalnia ją tylko ten, kto ją zdobył (<see cref="TryBegin"/> = true).
    /// </summary>
    public sealed class ModOperationReservations
    {
        private readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();

        public bool TryReserve(string? modName)
        {
            lock (_lock)
                return _reserved.Add(modName ?? string.Empty);
        }

        public void Release(string? modName)
        {
            lock (_lock)
                _reserved.Remove(modName ?? string.Empty);
        }

        /// <summary>
        /// Wejście do operacji na modzie: odmowa, gdy flaga zajętości karty jest już ustawiona albo ktoś
        /// trzyma rezerwację. Flagę sprawdzamy przed rezerwacją, więc odmowa niczego nie zostawia.
        /// </summary>
        public bool TryBegin(string? modName, bool cardFlagBusy) => !cardFlagBusy && TryReserve(modName);
    }
}
