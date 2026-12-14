using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    public sealed partial class ModPackService : IModPackService
    {
        public ModPackValidationResult ValidatePack(ModPack pack, bool externalDllConsentGiven)
        {
            var isCustomFull = pack.HasCustomFullMod;

            if (!isCustomFull && (pack.FullMod == null || pack.FullMod.Id <= 0))
            {
                return new ModPackValidationResult
                {
                    IsValid = false,
                    ErrorCode = "INVALID_FULL_MOD",
                    ErrorMessage = "Brak moda głównego w paczce."
                };
            }

            if (!isCustomFull)
            {
                var configs = ConfigManager.LoadConfig();
                var fullMod = configs.Find(c => c.Id == pack.FullMod!.Id);
                if (fullMod == null)
                {
                    return new ModPackValidationResult
                    {
                        IsValid = false,
                        ErrorCode = "MOD_NOT_IN_CATALOG",
                        ErrorMessage = "Mod główny nie istnieje w katalogu SUSModder."
                    };
                }
            }

            var pendingScan = pack.Installable == false ||
                (isCustomFull && string.Equals(pack.Status, "draft", StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(pack.Status, "scanning", StringComparison.OrdinalIgnoreCase) ||
                (isCustomFull && string.Equals(pack.CustomFullMod!.Status, "pending", StringComparison.OrdinalIgnoreCase));

            // Zablokowany zestaw albo odrzucony/podejrzany artefakt lub DLL to odrzucenie, nie "jeszcze skanowane".
            // Artefakty "pending" (HasNonCleanCustomArtifact) celowo zostają w gałęzi skanowania.
            if (pendingScan && (string.Equals(pack.Status, "blocked", StringComparison.OrdinalIgnoreCase) ||
                pack.CustomArtifacts.Any(a => IsRejectedOrSuspicious(a.Status)) ||
                pack.ExternalDlls.Any(d => IsRejectedOrSuspicious(d.VtStatus))))
            {
                return new ModPackValidationResult
                {
                    IsValid = false,
                    ErrorCode = "CUSTOM_CONTENT_REJECTED",
                    ErrorMessage = "Custom content is not clean - installation blocked.",
                    RequiresExternalDllConsent = pack.HasCustomContent,
                    BlocksExternalDllInstall = true
                };
            }

            if (pendingScan)
            {
                return new ModPackValidationResult
                {
                    IsValid = false,
                    ErrorCode = "CUSTOM_CONTENT_PENDING_SCAN",
                    ErrorMessage = "Custom content is still being scanned.",
                    RequiresExternalDllConsent = pack.HasCustomContent,
                    BlocksExternalDllInstall = pack.HasCustomContent
                };
            }

            if (string.Equals(pack.Status, "blocked", StringComparison.OrdinalIgnoreCase) ||
                pack.HasNonCleanCustomArtifact)
            {
                return new ModPackValidationResult
                {
                    IsValid = false,
                    ErrorCode = "CUSTOM_CONTENT_REJECTED",
                    ErrorMessage = "Custom content is not clean — installation blocked.",
                    RequiresExternalDllConsent = pack.HasCustomContent,
                    BlocksExternalDllInstall = true
                };
            }

            if (!pack.HasCustomContent)
                return new ModPackValidationResult { IsValid = true };

            if (pack.HasSuspiciousExternalDll || pack.HasNonCleanExternalDll)
            {
                return new ModPackValidationResult
                {
                    IsValid = false,
                    ErrorCode = pack.HasSuspiciousExternalDll ? "CUSTOM_CONTENT_SUSPICIOUS" : "CUSTOM_CONTENT_PENDING_SCAN",
                    ErrorMessage = "External DLL is not clean — installation blocked.",
                    RequiresExternalDllConsent = true,
                    BlocksExternalDllInstall = true
                };
            }

            if (!externalDllConsentGiven)
            {
                return new ModPackValidationResult
                {
                    IsValid = false,
                    ErrorCode = "CONSENT_REQUIRED",
                    ErrorMessage = "Wymagana zgoda na instalację zewnętrznych DLL.",
                    RequiresExternalDllConsent = true
                };
            }

            return new ModPackValidationResult { IsValid = true, RequiresExternalDllConsent = true };
        }

        private static bool IsRejectedOrSuspicious(string? status) =>
            string.Equals(status, "rejected", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "suspicious", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Oblicza SHA256 pliku (deklaracja external DLL przy tworzeniu paczki).
        /// </summary>
        public static string ComputeFileSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            var hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
