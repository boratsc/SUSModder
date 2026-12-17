using System;
using System.IO;
using System.Text.Json.Nodes;

namespace SUSModder.Core.Utilities
{
    /// <summary>Kod wyniku SetLobbyPlayers; tekst dla użytkownika buduje UI z plików lokalizacji.</summary>
    public enum LobbySetError
    {
        None,
        OutOfRange,
        ConfigMissing,
        InvalidFormat,
        ProcessingFailed
    }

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
        /// <param name="error">Kod błędu, jeśli wystąpił (szczegóły wyjątku trafiają tylko do logu)</param>
        /// <returns>true jeśli sukces, false jeśli błąd</returns>
        public static bool SetLobbyPlayers(int numPlayers, out LobbySetError error)
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return SetLobbyPlayers(numPlayers, userProfile, out error);
        }

        internal static bool SetLobbyPlayers(int numPlayers, string userProfileBase, out LobbySetError error)
        {
            error = LobbySetError.None;
            if (numPlayers < 4 || numPlayers > 255)
            {
                error = LobbySetError.OutOfRange;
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
                        SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[Lobby] Failed to process {relativePath}: {ex}");
                        error = LobbySetError.InvalidFormat;
                        continue;
                    }

                    if (document is null)
                    {
                        error = LobbySetError.InvalidFormat;
                        continue;
                    }

                    string customCode = GenerateCustomCode(numPlayers);

                    if (document is not JsonObject root
                        || root["multiplayer"] is not JsonObject multiplayer
                        || multiplayer["normalHostOptions"] is not JsonValue optionsNode
                        || !optionsNode.TryGetValue<string>(out var normalHostOptions))
                    {
                        error = LobbySetError.InvalidFormat;
                        continue;
                    }

                    if (normalHostOptions.Length < 12)
                    {
                        error = LobbySetError.InvalidFormat;
                        continue;
                    }

                    string updatedNormalHostOptions = $"{normalHostOptions.Substring(0, 8)}{customCode}{normalHostOptions.Substring(12)}";
                    multiplayer["normalHostOptions"] = updatedNormalHostOptions;

                    string updatedJsonContent = root.ToJsonString(JsonPresets.Indented);
                    File.WriteAllText(filePath, updatedJsonContent);

                    anyFileProcessed = true;
                }
                catch (Exception ex)
                {
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[Lobby] Failed to process {relativePath}: {ex}");
                    error = LobbySetError.ProcessingFailed;
                }
            }

            if (!anyFileProcessed)
            {
                if (error == LobbySetError.None)
                    error = LobbySetError.ConfigMissing;
                return false;
            }

            // Zapis do choć jednego pliku to sukces; błąd drugiego pliku jest już w logu.
            error = LobbySetError.None;
            return true;
        }
    }
}
