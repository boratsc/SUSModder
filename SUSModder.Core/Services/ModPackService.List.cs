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
        public Task<ModPackListResult> ListOwnPacksDetailedAsync(CancellationToken ct = default)
        {
            // Domyślnie używamy tego samego endpointu co ListOwnPacksDetailedAsync (GET /modpacks?creatorHash=...),
            // ale zwracamy rozszerzony wynik z activeCount/maxAllowed, jeśli API je zwróci.
            return ListOwnPacksDetailedInternalAsync(ct);
        }

        private async Task<ModPackListResult> ListOwnPacksDetailedInternalAsync(CancellationToken ct)
        {
            try
            {
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Get,
                    RelativePath = PackPath(),
                    Query = new Dictionary<string, string?> { ["creatorHash"] = CreatorHash },
                    UserHash = CreatorHash,
                    IncludeAuthToken = true
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPack] LIST detailed failed ({response.StatusCode}): {body}");
                    var err = ParseApiError(body);
                    return new ModPackListResult
                    {
                        Success = false,
                        StatusCode = (int)response.StatusCode,
                        ErrorCode = err?.Code ?? ((int)response.StatusCode).ToString(),
                        ErrorMessage = err?.Message ?? body,
                        Packs = Array.Empty<ModPackListEntry>()
                    };
                }

                return ParseListPacksResponse(body, (int)response.StatusCode);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] LIST detailed exception: {ex.Message}");
                return new ModPackListResult
                {
                    Success = false,
                    ErrorCode = "NETWORK_ERROR",
                    ErrorMessage = ex.Message,
                    Packs = Array.Empty<ModPackListEntry>()
                };
            }
        }
    }
}
