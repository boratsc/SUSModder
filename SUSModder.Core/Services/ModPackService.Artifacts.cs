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
        public async Task<ModPackExternalDll?> UploadExternalDllAsync(
            string packCode, string filePath, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode) || !File.Exists(filePath))
                return null;

            try
            {
                var normalized = ModPackCodeValidator.Normalize(packCode);
                var credential = WriteCredential(normalized, out _);
                if (credential == null)
                {
                    _log.Write($"[ModPack] Upload DLL aborted: owner token store unreadable ({normalized})");
                    return null;
                }
                using var form = new MultipartFormDataContent();
                await using var fileStream = File.OpenRead(filePath);
                var fileContent = new StreamContent(fileStream);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(fileContent, "file", Path.GetFileName(filePath));
                form.Add(new StringContent(credential), "creatorHash");

                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = $"{PackPath(normalized)}/dlls",
                    Content = form,
                    // Nagłówek tożsamości grupującej; autoryzacja zapisu wyłącznie przez pole creatorHash w formie.
                    UserHash = CreatorHash,
                    IncludeAuthToken = false
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPack] Upload DLL failed ({response.StatusCode}): {RedactSecrets(body, credential)}");
                    return null;
                }

                return ParseUploadExternalDllResponse(body);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] Upload DLL exception: {ex.Message}");
                return null;
            }
        }

        public async Task<ModPackCustomArtifact?> UploadCustomDllAsync(
            string packCode, string filePath, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode) || !File.Exists(filePath))
                return null;

            try
            {
                var normalized = ModPackCodeValidator.Normalize(packCode);
                var credential = WriteCredential(normalized, out _);
                if (credential == null)
                {
                    _log.Write($"[ModPack] Upload custom DLL aborted: owner token store unreadable ({normalized})");
                    return null;
                }
                using var form = new MultipartFormDataContent();
                await using var fileStream = File.OpenRead(filePath);
                var fileContent = new StreamContent(fileStream);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(fileContent, "file", Path.GetFileName(filePath));
                form.Add(new StringContent(credential), "creatorHash");

                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = $"{PackPath(normalized)}/dlls",
                    Content = form,
                    // Nagłówek tożsamości grupującej; autoryzacja zapisu wyłącznie przez pole creatorHash w formie.
                    UserHash = CreatorHash,
                    IncludeAuthToken = false
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPack] Upload custom DLL failed ({response.StatusCode}): {RedactSecrets(body, credential)}");
                    return null;
                }

                return ParseUploadCustomDllResponse(body);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] Upload custom DLL exception: {ex.Message}");
                return null;
            }
        }

        public async Task<ModPackArtifactStatusResult> GetExternalDllStatusAsync(
            string packCode, string sha256, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode) || string.IsNullOrWhiteSpace(sha256))
                return StatusError("INVALID_REQUEST", "Invalid pack code or SHA256.");

            var normalized = ModPackCodeValidator.Normalize(packCode);
            return await GetArtifactStatusAsync($"{PackPath(normalized)}/dlls/{Uri.EscapeDataString(sha256)}/status", ct);
        }

        public async Task<ModPackCustomArtifact?> DeclareGitHubCustomModAsync(
            string packCode, ModPackCustomGithubModRequest request, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode) || request == null || string.IsNullOrWhiteSpace(request.GithubUrl))
                return null;

            try
            {
                var normalized = ModPackCodeValidator.Normalize(packCode);
                var credential = WriteCredential(normalized, out _);
                if (credential == null)
                {
                    _log.Write($"[ModPack] Declare GitHub custom mod aborted: owner token store unreadable ({normalized})");
                    return null;
                }
                request.CreatorHash = credential;
                var payload = JsonSerializer.Serialize(request, JsonOptions);
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = $"{PackPath(normalized)}/custom-github-mods",
                    Content = content,
                    // Nagłówek tożsamości grupującej; autoryzacja zapisu wyłącznie przez pole creatorHash w body.
                    UserHash = CreatorHash,
                    IncludeAuthToken = false
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPack] Declare GitHub custom mod failed ({response.StatusCode}): {RedactSecrets(body, credential)}");
                    return null;
                }

                return ParseCustomArtifactResponse(body);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] Declare GitHub custom mod exception: {ex.Message}");
                return null;
            }
        }

        public async Task<ModPackArtifactStatusResult> GetCustomArtifactStatusAsync(
            string packCode, string artifactId, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode) || string.IsNullOrWhiteSpace(artifactId))
                return StatusError("INVALID_REQUEST", "Invalid pack code or artifact id.");

            var normalized = ModPackCodeValidator.Normalize(packCode);
            return await GetArtifactStatusAsync(
                $"{PackPath(normalized)}/custom-artifacts/{Uri.EscapeDataString(artifactId)}/status",
                ct);
        }

        public async Task<ModPackFinalizeResult> FinalizePackAsync(string packCode, CancellationToken ct = default)
        {
            if (!ModPackCodeValidator.IsValid(packCode))
                return new ModPackFinalizeResult { Success = false, ErrorCode = "INVALID_PACK_CODE" };

            try
            {
                var normalized = ModPackCodeValidator.Normalize(packCode);
                var credential = WriteCredential(normalized, out var hasToken);
                if (credential == null)
                {
                    return new ModPackFinalizeResult
                    {
                        Success = false,
                        ErrorCode = "OWNER_TOKEN_UNREADABLE",
                        ErrorMessage = OwnerTokenUnreadableMessage
                    };
                }
                var finalizeBody = JsonSerializer.Serialize(new { creatorHash = credential }, JsonOptions);
                using var content = new StringContent(finalizeBody, Encoding.UTF8, "application/json");
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = $"{PackPath(normalized)}/finalize",
                    Content = content,
                    // Nagłówek tożsamości grupującej; autoryzacja zapisu wyłącznie przez pole creatorHash w body.
                    UserHash = CreatorHash,
                    IncludeAuthToken = false
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    var err = ParseApiError(body);
                    _log.Write($"[ModPack] Finalize {normalized} failed ({response.StatusCode}): {RedactSecrets(body, credential)}");
                    // PACK_NOT_MANAGEABLE tylko gdy serwer nie podał stabilnego kodu innego niż FORBIDDEN.
                    var notManageable = !hasToken && response.StatusCode == System.Net.HttpStatusCode.Forbidden &&
                        (string.IsNullOrEmpty(err?.Code) || string.Equals(err.Code, "FORBIDDEN", StringComparison.OrdinalIgnoreCase));
                    return new ModPackFinalizeResult
                    {
                        Success = false,
                        ErrorCode = notManageable ? "PACK_NOT_MANAGEABLE" : err?.Code ?? response.StatusCode.ToString(),
                        ErrorMessage = notManageable
                            ? CoreText.Get("ModPacks.Errors.NotManageable")
                            : RedactSecrets(err?.Message ?? body, credential)
                    };
                }

                return ParseFinalizeResponse(body);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] Finalize exception: {ex.Message}");
                return new ModPackFinalizeResult
                {
                    Success = false,
                    ErrorCode = "NETWORK_ERROR",
                    ErrorMessage = ex.Message
                };
            }
        }
    }
}
