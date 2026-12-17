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
        public async Task<ModPackCreateResult> CreatePackAsync(ModPackCreateRequest request, CancellationToken ct = default)
        {
            try
            {
                if (!AnonymousUserHash.IsValid(CreatorHash))
                {
                    _log.Write($"[ModPack] Abort POST: invalid CreatorHash (len={CreatorHash?.Length ?? 0})");
                    return new ModPackCreateResult
                    {
                        Success = false,
                        ErrorCode = "INVALID_CREATOR_HASH",
                        ErrorMessage = "Invalid creatorHash format (64 hex chars)"
                    };
                }

                request.CreatorHash = CreatorHash;
                var json = ModPackCreateRequestSerializer.ToJson(request);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = PackPath(),
                    Content = content,
                    UserHash = CreatorHash,
                    IncludeAuthToken = true
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    var err = ParseApiError(body);
                    if (IsInvalidCreatorHashError(err, body))
                    {
                        var prefix = CreatorHash.Length >= 8 ? CreatorHash[..8] : CreatorHash;
                        _log.Write($"[ModPack] API rejected creatorHash (len={CreatorHash.Length}, prefix={prefix}…): {RedactSecrets(body, null)}");
                    }
                    else
                    {
                        _log.Write($"[ModPack] POST failed ({response.StatusCode}): {RedactSecrets(body, null)}");
                    }

                    return new ModPackCreateResult
                    {
                        Success = false,
                        ErrorCode = NormalizeCreatorHashErrorCode(err, body)
                            ?? err?.Code
                            ?? response.StatusCode.ToString(),
                        ErrorMessage = RedactSecrets(err?.Message ?? body, null)
                    };
                }

                var result = ParseCreatePackResponse(body);
                if (result == null || string.IsNullOrWhiteSpace(result.PackCode))
                {
                    _log.Write($"[ModPack] POST unexpected response: {RedactSecrets(body, result?.OwnerToken)}");
                    return new ModPackCreateResult
                    {
                        Success = false,
                        ErrorCode = "INVALID_RESPONSE",
                        ErrorMessage = CoreText.Get("ModPacks.Errors.CreateInvalidResponse")
                    };
                }

                // Token musi być zapisany PRZED uploadem DLL/finalizacją; błąd zapisu = fail-closed.
                if (result.OwnerToken != null)
                {
                    try
                    {
                        PackOwnerTokenStore.Save(_ownerTokenStorePath, ModPackCodeValidator.Normalize(result.PackCode), result.OwnerToken);
                    }
                    catch (Exception ex)
                    {
                        _log.Write($"[ModPack] ownerToken store failed: {ex.GetType().Name}: {ex.Message}");
                        result.Success = false;
                        result.ErrorCode = "OWNER_TOKEN_STORE_FAILED";
                        result.ErrorMessage = CoreText.Get("ModPacks.Errors.OwnerTokenStoreFailed");
                        return result;
                    }
                }

                await UploadPendingExternalDllsAsync(result.PackCode, request.ExternalDllFilePaths, ct);

                return result;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] POST exception: {ex.Message}");
                return new ModPackCreateResult
                {
                    Success = false,
                    ErrorCode = "NETWORK_ERROR",
                    ErrorMessage = ex.Message
                };
            }
        }

        public async Task<ModPack?> GetPackAsync(string packCode, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode))
                return null;

            var normalized = ModPackCodeValidator.Normalize(packCode);
            try
            {
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Get,
                    RelativePath = PackPath(normalized)
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.StatusCode == System.Net.HttpStatusCode.Gone ||
                    response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    _log.Write($"[ModPack] GET {normalized}: {response.StatusCode}");
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPack] GET failed ({response.StatusCode}): {body}");
                    return null;
                }

                var pack = TryDeserialize<GetPackApiResponse>(body)?.Pack;
                pack ??= ParsePackFromJson(body);

                // Ścieżka bezpośredniej deserializacji omija ParsePackElement — normalizuj tutaj też.
                if (pack != null)
                    pack.OwnershipMode = NormalizeOwnershipMode(pack.OwnershipMode);

                if (pack != null && string.IsNullOrEmpty(pack.PackCode))
                    pack.PackCode = normalized;

                if (pack != null)
                    _log.Write($"[ModPack] GET {normalized}: mod={pack.ModName}, fullMod={pack.FullMod?.Id}, dlls={pack.DllMods.Count}");

                if (pack == null)
                    _log.Write($"[ModPack] GET {normalized}: nie rozpoznano formatu odpowiedzi.");

                return pack;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] GET exception: {ex.Message}");
                return null;
            }
        }

        public async Task<ModPackDeleteResult> DeletePackDetailedAsync(string packCode, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode))
            {
                return new ModPackDeleteResult
                {
                    Success = false,
                    ErrorCode = "INVALID_PACK_CODE",
                    ErrorMessage = CoreText.Get("ModPacks.Errors.InvalidPackCode")
                };
            }

            try
            {
                var normalized = ModPackCodeValidator.Normalize(packCode);
                var credential = WriteCredential(normalized, out var hasToken);
                if (credential == null)
                {
                    return new ModPackDeleteResult
                    {
                        Success = false,
                        ErrorCode = "OWNER_TOKEN_UNREADABLE",
                        ErrorMessage = OwnerTokenUnreadableMessage
                    };
                }
                var payload = JsonSerializer.Serialize(new { creatorHash = credential }, JsonOptions);
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Delete,
                    RelativePath = PackPath(normalized),
                    Content = content,
                    // Nagłówek tożsamości grupującej; autoryzacja zapisu wyłącznie przez pole creatorHash w body.
                    UserHash = CreatorHash,
                    IncludeAuthToken = true
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPack] DELETE {normalized}: ok");
                    return new ModPackDeleteResult
                    {
                        Success = true,
                        StatusCode = (int)response.StatusCode
                    };
                }

                var err = ParseApiError(body);
                _log.Write($"[ModPack] DELETE {normalized} failed ({response.StatusCode}): {RedactSecrets(body, credential)}");
                // PACK_NOT_MANAGEABLE tylko gdy serwer nie podał stabilnego kodu innego niż FORBIDDEN.
                var notManageable = !hasToken && response.StatusCode == System.Net.HttpStatusCode.Forbidden &&
                    (string.IsNullOrEmpty(err?.Code) || string.Equals(err.Code, "FORBIDDEN", StringComparison.OrdinalIgnoreCase));
                return new ModPackDeleteResult
                {
                    Success = false,
                    ErrorCode = notManageable ? "PACK_NOT_MANAGEABLE" : err?.Code ?? ((int)response.StatusCode).ToString(),
                    ErrorMessage = notManageable
                        ? CoreText.Get("ModPacks.Errors.NotManageable")
                        : RedactSecrets(err?.Message, credential),
                    StatusCode = (int)response.StatusCode
                };
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] DELETE exception: {ex.Message}");
                return new ModPackDeleteResult
                {
                    Success = false,
                    ErrorCode = "NETWORK_ERROR",
                    ErrorMessage = ex.Message
                };
            }
        }
    }
}
