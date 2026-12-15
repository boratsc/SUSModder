using System;
using System.Threading.Tasks;

namespace SUSModder.Core.Utilities
{
    /// <summary>
    /// Zapisy ApiSet.ini po decyzji z dialogu SUStats przy uruchomieniu.
    /// Anulowanie (null) nie może niczego zmieniać: istniejący ApiSet.ini i wybór serwera zostają.
    /// </summary>
    public static class SUStatsLaunchChoice
    {
        /// <returns>false, gdy użytkownik anulował (uruchomienie ma zostać przerwane).</returns>
        public static async Task<bool> ApplyAsync(
            bool? choice,
            Func<Task> removeApiSetFile,
            Func<Task> createApiSetFile,
            Action clearSelection)
        {
            if (choice == null)
                return false;

            await removeApiSetFile();
            if (choice.Value)
                await createApiSetFile();
            else
                clearSelection();

            return true;
        }
    }
}
