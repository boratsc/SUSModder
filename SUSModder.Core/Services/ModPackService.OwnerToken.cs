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
using SUSModder.Core.Services.Localization;

namespace SUSModder.Core.Services
{
    public sealed partial class ModPackService : IModPackService
    {
        /// <summary>
        /// Czy lokalny magazyn ma token właściciela tej paczki (do gatingu akcji zapisu w UI).
        /// Niepoprawny kod lub błąd odczytu magazynu → false (fail-closed). Nie wystawia tokenu.
        /// </summary>
        public bool HasOwnerToken(string packCode) => GetOwnerTokenState(packCode) == OwnerTokenState.Available;

        /// <summary>Tri-state magazynu dla UI: Missing (legacy) vs Unreadable (błąd odczytu) vs Available.</summary>
        public OwnerTokenState GetOwnerTokenState(string packCode) =>
            ModPackCodeValidator.IsValid(packCode)
                ? PackOwnerTokenStore.GetState(_ownerTokenStorePath, ModPackCodeValidator.Normalize(packCode), out _)
                : OwnerTokenState.Missing;

        /// <summary>Migawka stanów dla wielu paczek po JEDNYM odczycie pliku magazynu (bez IO per paczka na wątku UI).</summary>
        public IReadOnlyDictionary<string, OwnerTokenState> GetOwnerTokenStates(IEnumerable<string> packCodes) =>
            PackOwnerTokenStore.GetStates(_ownerTokenStorePath, packCodes);

        private static readonly System.Text.RegularExpressions.Regex OwnerTokenJsonRegex = new(
            "(\"(?:ownerToken|owner_token)\")\\s*:\\s*\"[^\"]*\"",
            System.Text.RegularExpressions.RegexOptions.Compiled |
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Redakcja ciał odpowiedzi przed logiem/UI: klucze ownerToken/owner_token (case-insensitive)
        /// oraz wartości bieżących credentiali (token, CreatorHash) w dowolnej treści.
        /// </summary>
        private string? RedactSecrets(string? text, string? credential)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            var redacted = OwnerTokenJsonRegex.Replace(text, "$1:\"[redacted]\"");
            if (!string.IsNullOrEmpty(credential))
                redacted = redacted.Replace(credential, "[redacted]", StringComparison.OrdinalIgnoreCase);
            return redacted.Replace(CreatorHash, "[redacted]", StringComparison.OrdinalIgnoreCase);
        }

        private static string OwnerTokenUnreadableMessage => CoreText.Get("ModPacks.Errors.OwnerTokenUnreadable");
    }
}
