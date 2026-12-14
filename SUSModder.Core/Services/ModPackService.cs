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

        private const string OwnerTokenUnreadableMessage =
            "Nie udało się sprawdzić uprawnień do tego zestawu. Spróbuj ponownie.";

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
                        ErrorMessage = "Nieoczekiwana odpowiedź serwera przy tworzeniu zestawu."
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
                        result.ErrorMessage = "Zestaw został utworzony, ale nie można nim zarządzać z tego urządzenia.";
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
                    ErrorMessage = "Nieprawidłowy kod paczki."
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
                        ? "Tej paczki nie można już edytować z tego urządzenia. Wygaśnie ona sama."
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

        private ModPackListResult ParseListPacksResponse(string body, int statusCode)
        {
            var result = new ModPackListResult { StatusCode = statusCode };

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                JsonElement listContainer = root;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("data", out var dataEl) &&
                    dataEl.ValueKind == JsonValueKind.Object)
                {
                    listContainer = dataEl;
                }

                if (listContainer.TryGetProperty("packs", out var packsEl) &&
                    packsEl.ValueKind == JsonValueKind.Array)
                {
                    var list = new List<ModPackListEntry>();
                    foreach (var el in packsEl.EnumerateArray())
                    {
                        var entry = ParseListEntryElement(el);
                        if (entry != null)
                            list.Add(entry);
                    }
                    result.Packs = list;
                }

                if (listContainer.TryGetProperty("activeCount", out var ac) &&
                    ac.ValueKind == JsonValueKind.Number && ac.TryGetInt32(out var active))
                {
                    result.ActiveCount = active;
                }

                if (listContainer.TryGetProperty("maxAllowed", out var mx) &&
                    mx.ValueKind == JsonValueKind.Number && mx.TryGetInt32(out var max))
                {
                    result.MaxAllowed = max;
                }

                result.Success = true;

                // Fallback: jeśli API nie zwróciło activeCount, wylicz z listy.
                if (result.ActiveCount == 0)
                    result.ActiveCount = result.Packs.Count(p => p.Active);
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPack] LIST parse exception: {ex.Message}");
                result.Success = false;
                result.ErrorCode = "INVALID_RESPONSE";
                result.ErrorMessage = ex.Message;
            }

            return result;
        }

        private static ModPackListEntry? ParseListEntryElement(JsonElement el)
        {
            if (el.ValueKind != JsonValueKind.Object)
                return null;

            DateTimeOffset? createdAt = null;
            DateTimeOffset? expiresAt = null;

            if (el.TryGetProperty("createdAt", out var ca) && ca.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(ca.GetString(), out var parsedCreated))
            {
                createdAt = parsedCreated;
            }
            if (el.TryGetProperty("expiresAt", out var ea) && ea.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(ea.GetString(), out var parsedExpires))
            {
                expiresAt = parsedExpires;
            }

            return new ModPackListEntry
            {
                PackId = GetString(el, "id", "packId", "pack_id") ?? string.Empty,
                PackCode = GetString(el, "packCode", "pack_code") ?? string.Empty,
                ModName = GetString(el, "modName", "mod_name"),
                FullModId = GetInt(el, "fullModId", "full_mod_id"),
                FullModVersion = GetString(el, "fullModVersion", "full_mod_version") ?? string.Empty,
                TtlDays = GetInt(el, "ttlDays", "ttl_days"),
                VtStatus = GetString(el, "vtStatus", "vt_status") ?? "unknown",
                DllCount = GetInt(el, "dllCount", "dll_count"),
                ExternalDllCount = GetInt(el, "externalDllCount", "external_dll_count"),
                CreatedAt = createdAt,
                ExpiresAt = expiresAt,
                Active = GetBool(el, "active") || GetBool(el, "is_active"),
                OwnershipMode = NormalizeOwnershipMode(GetString(el, "ownershipMode", "ownership_mode"))
            };
        }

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
                            ? "Tej paczki nie można już edytować z tego urządzenia. Wygaśnie ona sama."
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
