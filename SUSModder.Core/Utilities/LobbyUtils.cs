using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SUSModder.Core.Utilities
{
    public static class LobbyUtils
    {
        public static string GenerateCustomCode(int value)
        {
            byte[] bytes = new byte[] { 0x00, (byte)value, 0x01 };
            return Convert.ToBase64String(bytes);
        }

        /// <summary>
        /// Ustawia liczbę graczy w plikach konfiguracyjnych ToU (obsługuje settings.amogus_TOU oraz settings.amogus_TOUMira).
        /// </summary>
        /// <param name="numPlayers">Liczba graczy (4-255)</param>
        /// <param name="errorMessage">Zwraca komunikat błędu jeśli wystąpił</param>
        /// <returns>true jeśli sukces, false jeśli błąd</returns>
        public static bool SetLobbyPlayers(int numPlayers, out string errorMessage)
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return SetLobbyPlayers(numPlayers, userProfile, out errorMessage);
        }

        internal static bool SetLobbyPlayers(int numPlayers, string userProfileBase, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (numPlayers < 4 || numPlayers > 255)
            {
                errorMessage = "Liczba graczy musi być w zakresie 4-255.";
                return false;
            }

            string[] fileNames = new[]
            {
                @"AppData\LocalLow\Innersloth\Among Us\settings.amogus_TOU",
                @"AppData\LocalLow\Innersloth\Among Us\settings.amogus_TOUMira"
            };

            bool anyFileProcessed = false;
            foreach (var relativePath in fileNames)
            {
                string filePath = Path.Combine(userProfileBase, relativePath);
                if (!File.Exists(filePath))
                    continue;

                try
                {
                    string jsonContent = File.ReadAllText(filePath);
                    JsonNode? document;
                    try
                    {
                        document = JsonNode.Parse(jsonContent);
                    }
                    catch (Exception ex)
                    {
                        errorMessage = $"Błąd podczas przetwarzania pliku {relativePath}: {ex.Message}";
                        continue;
                    }

                    if (document is null)
                    {
                        errorMessage = $"Błąd podczas odczytu pliku konfiguracyjnego: {relativePath}";
                        continue;
                    }

                    string customCode = GenerateCustomCode(numPlayers);

                    if (document is not JsonObject root
                        || root["multiplayer"] is not JsonObject multiplayer
                        || multiplayer["normalHostOptions"] is not JsonValue optionsNode
                        || !optionsNode.TryGetValue<string>(out var normalHostOptions))
                    {
                        errorMessage = $"Plik konfiguracyjny {relativePath} ma nieprawidłowy format.";
                        continue;
                    }

                    if (normalHostOptions.Length < 12)
                    {
                        errorMessage = $"Plik konfiguracyjny {relativePath} ma nieprawidłowy format.";
                        continue;
                    }

                    string updatedNormalHostOptions = $"{normalHostOptions.Substring(0, 8)}{customCode}{normalHostOptions.Substring(12)}";
                    multiplayer["normalHostOptions"] = updatedNormalHostOptions;

                    string updatedJsonContent = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(filePath, updatedJsonContent);

                    anyFileProcessed = true;
                }
                catch (Exception ex)
                {
                    errorMessage = $"Błąd podczas przetwarzania pliku {relativePath}: {ex.Message}";
                }
            }

            if (!anyFileProcessed)
            {
                if (string.IsNullOrEmpty(errorMessage))
                    errorMessage = "Brak pliku konfiguracyjnego ToU - uruchom grę z modem, zamknij i spróbuj ponownie.";
                return false;
            }

            return true;
        }
    }
}
