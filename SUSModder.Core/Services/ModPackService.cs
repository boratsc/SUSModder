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
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly IDiagnosticsOutput _log;
        private readonly ISUSModderApiClient _apiClient;
        private readonly string? _ownerTokenStorePath;

        public ModPackService(
            IConfiguration configuration,
            IDiagnosticsOutput log,
            IHardwareIdProvider hardwareIdProvider,
            ISUSModderApiClient? apiClient = null,
            string? ownerTokenStorePath = null)
        {
            _ = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            var rawHash = (hardwareIdProvider ?? throw new ArgumentNullException(nameof(hardwareIdProvider)))
                .GetAnonymousUserHash();
            // Obrona przed historycznym fallbackiem GUID "N" (32 hex) i innymi niepoprawnymi wartościami.
            CreatorHash = AnonymousUserHash.EnsureValid(rawHash);
            if (!string.Equals(rawHash, CreatorHash, StringComparison.Ordinal))
                _log.Write($"[ModPack] creatorHash znormalizowany (len {rawHash?.Length ?? 0} → {CreatorHash.Length})");
            _apiClient = apiClient ?? SUSModderApiClientProvider.TryGetDefault()
                ?? new SUSModderApiClient(configuration, log);
            _ownerTokenStorePath = ownerTokenStorePath ?? PackOwnerTokenStore.DefaultPath;
        }

        public string CreatorHash { get; }

        private static string PackPath(string? path = null) =>
            string.IsNullOrWhiteSpace(path) ? "modpacks" : $"modpacks/{path.TrimStart('/')}";

        /// <summary>
        /// Token właściciela z magazynu, gdy istnieje; w przeciwnym razie legacy CreatorHash.
        /// null = magazyn nieczytelny (Unreadable) — fail-closed, nie wysyłać hashu czatu dla chronionej paczki.
        /// </summary>
        private string? WriteCredential(string normalizedCode, out bool hasToken)
        {
            var state = PackOwnerTokenStore.GetState(_ownerTokenStorePath, normalizedCode, out var token);
            hasToken = state == OwnerTokenState.Available;
            return state switch
            {
                OwnerTokenState.Available => token,
                OwnerTokenState.Unreadable => null,
                _ => CreatorHash
            };
        }
    }
}
