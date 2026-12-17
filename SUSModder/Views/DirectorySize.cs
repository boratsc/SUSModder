using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SUSModder.Views;

internal static class DirectorySize
{
        /// <summary>
        /// Suma rozmiarów istniejących katalogów (puste ścieżki i duplikaty bez względu na wielkość liter pomijane)
        /// i liczba policzonych katalogów. Wspólny pomiar dialogów usuwania (SUS-50).
        /// </summary>
        internal static (long Bytes, int Count) Measure(IEnumerable<string?> paths)
        {
            long total = 0;
            var count = 0;
            foreach (var path in paths
                         .Where(p => !string.IsNullOrWhiteSpace(p))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(path))
                    continue;

                total += GetDirectorySize(path!);
                count++;
            }

            return (total, count);
        }

        internal static long GetDirectorySize(string path)
        {
            var dirInfo = new DirectoryInfo(path);
            long size = 0;

            try
            {
                // Suma plików w tym katalogu
                foreach (var file in dirInfo.GetFiles())
                {
                    size += file.Length;
                }

                // Rekurencyjnie dla podkatalogów
                foreach (var dir in dirInfo.GetDirectories())
                {
                    try
                    {
                        size += GetDirectorySize(dir.FullName);
                    }
                    catch
                    {
                        // Pomiń katalogi do których nie ma dostępu
                    }
                }
            }
            catch
            {
                // Pomiń błędy dostępu
            }

            return size;
        }

}
