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
        private async Task UploadPendingExternalDllsAsync(
            string packCode,
            IReadOnlyList<string> filePaths,
            CancellationToken ct)
        {
            if (filePaths.Count == 0)
                return;

            foreach (var filePath in filePaths)
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    _log.Write($"[ModPack] Pominięto upload external DLL — brak pliku: {Path.GetFileName(filePath)}");
                    continue;
                }

                var uploaded = await UploadExternalDllAsync(packCode, filePath, ct);
                if (uploaded == null)
                    _log.Write($"[ModPack] Upload external DLL nie powiódł się: {Path.GetFileName(filePath)}");
            }
        }

        private async Task<ModPackArtifactStatusResult> GetArtifactStatusAsync(string relativePath, CancellationToken ct)
        {
            try
            {
                var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Get,
                    RelativePath = relativePath,
                    IncludeAuthToken = false
                }, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    var err = ParseApiError(body);
                    return StatusError(err?.Code ?? response.StatusCode.ToString(), err?.Message ?? body);
                }

                return ParseArtifactStatusResponse(body);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] Artifact status exception: {ex.Message}");
                return StatusError("NETWORK_ERROR", ex.Message);
            }
        }

        private static ModPackArtifactStatusResult StatusError(string code, string? message = null) => new()
        {
            Success = false,
            ErrorCode = code,
            ErrorMessage = message,
            Status = "unknown"
        };
    }
}
