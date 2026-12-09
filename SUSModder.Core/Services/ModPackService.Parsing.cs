using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    public sealed partial class ModPackService
    {
        private static ModPackCreateResult? ParseCreatePackResponse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (root.TryGetProperty("data", out var dataEl))
                    return ParseCreatePackElement(dataEl);

                if (root.TryGetProperty("packCode", out _))
                    return ParseCreatePackElement(root);

                var legacy = TryDeserialize<CreatePackApiResponse>(json);
                if (legacy == null)
                    return null;

                return new ModPackCreateResult
                {
                    Success = legacy.Success,
                    PackId = legacy.PackId,
                    PackCode = legacy.PackCode,
                    ShareUrl = legacy.ShareUrl,
                    DeepLink = legacy.DeepLink,
                    ExpiresAt = legacy.ExpiresAt
                };
            }
            catch
            {
                return null;
            }
        }

        private static ModPackCreateResult ParseCreatePackElement(JsonElement el)
        {
            DateTimeOffset? expiresAt = null;
            if (el.TryGetProperty("expiresAt", out var exp) &&
                exp.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(exp.GetString(), out var parsed))
                expiresAt = parsed;

            // Brak/niepoprawny token (stary backend) → null → ścieżka legacy.
            // Token akceptuje dowolny case hex i jest zapisywany/wysyłany dokładnie jak zwrócony przez serwer.
            var ownerToken = GetString(el, "ownerToken", "owner_token");
            if (!PackOwnerTokenStore.IsValidTokenFormat(ownerToken))
                ownerToken = null;

                return new ModPackCreateResult
                {
                    Success = true,
                    PackId = GetString(el, "packId", "pack_id"),
                    PackCode = GetString(el, "packCode", "pack_code"),
                    ShareUrl = GetString(el, "shareUrl", "share_url"),
                    DeepLink = GetString(el, "deepLink", "deep_link"),
                    ExpiresAt = expiresAt,
                    Status = GetString(el, "status") ?? "ready",
                    Installable = GetNullableBool(el, "installable"),
                    CustomArtifacts = ParseCustomArtifacts(el),
                    OwnerToken = ownerToken
                };
            }

        private static ApiErrorBody? ParseApiError(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var errorEl) && errorEl.ValueKind == JsonValueKind.Object)
                    return JsonSerializer.Deserialize<ApiErrorBody>(errorEl.GetRawText(), JsonOptions);

                var legacy = TryDeserialize<ApiErrorResponse>(json);
                if (legacy == null)
                    return null;

                return new ApiErrorBody
                {
                    Code = legacy.ErrorCode,
                    Message = legacy.DisplayMessage
                };
            }
            catch
            {
                return null;
            }
        }

        private static bool IsInvalidCreatorHashError(ApiErrorBody? err, string body)
        {
            if (string.Equals(err?.Code, "INVALID_CREATOR_HASH", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(err?.Code, "VALIDATION_ERROR", StringComparison.OrdinalIgnoreCase) &&
                ContainsCreatorHashFormatMessage(err?.Message))
            {
                return true;
            }

            return ContainsCreatorHashFormatMessage(err?.Message) || ContainsCreatorHashFormatMessage(body);
        }

        private static string? NormalizeCreatorHashErrorCode(ApiErrorBody? err, string body) =>
            IsInvalidCreatorHashError(err, body) ? "INVALID_CREATOR_HASH" : null;

        private static bool ContainsCreatorHashFormatMessage(string? text) =>
            !string.IsNullOrEmpty(text) &&
            text.Contains("creatorHash", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("64 hex", StringComparison.OrdinalIgnoreCase);

        internal static ModPack? ParsePackFromJsonForTests(string json) => ParsePackFromJson(json);

        private static ModPack? ParsePackFromJson(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("data", out var dataEl))
                {
                    if (dataEl.TryGetProperty("pack", out var nestedPack))
                        return ParsePackElement(nestedPack);
                    if (dataEl.ValueKind == JsonValueKind.Object && dataEl.TryGetProperty("packCode", out _))
                        return ParsePackElement(dataEl);
                }
                if (root.TryGetProperty("pack", out var packEl))
                    return ParsePackElement(packEl);
            }
            catch
            {
                // Nieprawidłowy JSON: wołający loguje pusty wynik przez _log (ParsePackFromJson nie ma sinka).
            }

            return null;
        }

        private static ModPack ParsePackElement(JsonElement el)
        {
            var pack = new ModPack
            {
                PackId = GetString(el, "packId", "pack_id") ?? string.Empty,
                PackCode = GetString(el, "packCode", "pack_code") ?? string.Empty,
                CreatorName = GetString(el, "creatorName", "creator_name"),
                ModName = GetString(el, "modName", "mod_name"),
                DiscordInvite = GetString(el, "discordInvite", "discord_invite"),
                IncludeIntegrationDll = GetBool(el, "includeIntegrationDll", "include_integration_dll"),
                TtlDays = GetInt(el, "ttlDays", "ttl_days") is var ttl && ttl > 0 ? ttl : 30,
                VtStatus = GetString(el, "vtStatus", "vt_status") ?? "unknown",
                Status = GetString(el, "status") ?? "ready",
                Installable = GetNullableBool(el, "installable"),
                OwnershipMode = NormalizeOwnershipMode(GetString(el, "ownershipMode", "ownership_mode"))
            };

            if (TryGetProperty(el, "fullMod", "full_mod", out var fullModEl))
            {
                pack.FullMod = new ModPackFullMod
                {
                    Id = GetInt(fullModEl, "id"),
                    Version = GetString(fullModEl, "version") ?? "latest"
                };
            }
            else
            {
                var fullModId = GetInt(el, "fullModId", "full_mod_id");
                if (fullModId > 0)
                {
                    pack.FullMod = new ModPackFullMod
                    {
                        Id = fullModId,
                        Version = GetString(el, "fullModVersion", "full_mod_version") ?? "latest"
                    };
                }
            }

            if (TryGetProperty(el, "expiresAt", "expires_at", out var exp) &&
                exp.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(exp.GetString(), out var expires))
                pack.ExpiresAt = expires;

            if (TryGetProperty(el, "createdAt", "created_at", out var created) &&
                created.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(created.GetString(), out var createdAt))
                pack.CreatedAt = createdAt;

            if (TryGetProperty(el, "dllMods", "dll_mods", out var dlls) && dlls.ValueKind == JsonValueKind.Array)
            {
                var list = new List<ModPackDllMod>();
                foreach (var item in dlls.EnumerateArray())
                {
                    list.Add(new ModPackDllMod
                    {
                        DllModId = GetInt(item, "dllModId", "dll_mod_id"),
                        DllModVersion = GetString(item, "dllModVersion", "dll_mod_version") ?? "latest"
                    });
                }
                pack.DllMods = list;
            }

            if (TryGetProperty(el, "externalDlls", "external_dlls", out var ext) && ext.ValueKind == JsonValueKind.Array)
            {
                var list = new List<ModPackExternalDll>();
                foreach (var item in ext.EnumerateArray())
                {
                    list.Add(ParseExternalDll(item));
                }
                pack.ExternalDlls = list;
            }

            pack.CustomArtifacts = ParseCustomArtifacts(el);
            pack.CustomFullMod = FindCustomFullArtifact(pack.CustomArtifacts);

            if (el.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
                pack.Metadata = metadata.Clone();

            if (TryGetProperty(el, "touConfig", "tou_config", out var tou))
                pack.TouConfig = tou.Clone();

            // Podgląd i instalacja pokazują wersję gry z metadata, gdy artefakt ją pomija. Naprawa NIE polega na tej
            // kopii: czyta surowe Metadata (bez Trim), więc odstająca spacja w metadata nie zostanie tu ukryta.
            if (pack.CustomFullMod != null &&
                string.IsNullOrWhiteSpace(pack.CustomFullMod.AmongVersion) &&
                TryReadAmongVersionFromMetadata(pack.Metadata, out var amongFromMeta))
            {
                pack.CustomFullMod.AmongVersion = amongFromMeta;
                pack.CustomFullMod.AmongVersionFromMetadata = true;
            }

            return pack;
        }

        private static ModPackExternalDll ParseExternalDll(JsonElement item) => new()
        {
            Id = GetInt(item, "id"),
            FileName = GetString(item, "fileName", "file_name") ?? string.Empty,
            Sha256 = GetString(item, "sha256", "fileSha256", "file_sha256") ?? string.Empty,
            FileSize = GetLong(item, "fileSize", "file_size"),
            VtStatus = GetString(item, "vtStatus", "vt_status", "status") ?? "unknown",
            VtPermalink = GetString(item, "vtPermalink", "vt_permalink"),
            DownloadUrl = GetString(item, "downloadUrl", "download_url"),
            DllInstallPath = GetString(item, "dllInstallPath", "dll_install_path"),
            Version = GetString(item, "version")
        };

        private static ModPackCustomArtifact ParseCustomArtifact(JsonElement item)
        {
            var artifact = new ModPackCustomArtifact
            {
                ArtifactId = GetString(item, "artifactId", "artifact_id", "id") ?? string.Empty,
                SourceKind = GetString(item, "sourceKind", "source_kind") ?? "uploaded_dll",
                ModType = GetString(item, "modType", "mod_type") ?? "dll",
                DisplayName = GetString(item, "displayName", "display_name", "fileName", "file_name") ?? string.Empty,
                Version = GetString(item, "version"),
                AmongVersion = GetString(item, "amongVersion", "among_version"),
                OriginalSourceUrl = GetString(item, "originalSourceUrl", "original_source_url", "githubUrl", "github_url"),
                FileName = GetString(item, "fileName", "file_name") ?? string.Empty,
                Sha256 = GetString(item, "sha256", "fileSha256", "file_sha256") ?? string.Empty,
                FileSize = GetLong(item, "fileSize", "file_size"),
                Status = GetString(item, "status", "vtStatus", "vt_status") ?? "pending",
                VtPermalink = GetString(item, "vtPermalink", "vt_permalink"),
                DownloadUrl = GetString(item, "downloadUrl", "download_url"),
                DllInstallPath = GetString(item, "dllInstallPath", "dll_install_path")
            };

            if (TryGetProperty(item, "structureWarnings", "structure_warnings", out var warnings) &&
                warnings.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var warning in warnings.EnumerateArray())
                {
                    if (warning.ValueKind == JsonValueKind.String && warning.GetString() is { } text)
                        list.Add(text);
                }
                artifact.StructureWarnings = list;
            }

            return artifact;
        }

        private static IReadOnlyList<ModPackCustomArtifact> ParseCustomArtifacts(JsonElement el)
        {
            if (!TryGetProperty(el, "customArtifacts", "custom_artifacts", out var artifacts) ||
                artifacts.ValueKind != JsonValueKind.Array)
                return Array.Empty<ModPackCustomArtifact>();

            var list = new List<ModPackCustomArtifact>();
            foreach (var item in artifacts.EnumerateArray())
                list.Add(ParseCustomArtifact(item));
            return list;
        }

        private static ModPackCustomArtifact? FindCustomFullArtifact(IReadOnlyList<ModPackCustomArtifact> artifacts)
        {
            foreach (var artifact in artifacts)
            {
                if (string.Equals(artifact.ModType, "full", StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(artifact.SourceKind, "github_full", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(artifact.SourceKind, "uploaded_full", StringComparison.OrdinalIgnoreCase)))
                {
                    return artifact;
                }
            }

            return null;
        }

        private static ModPackCustomArtifact? ParseUploadCustomDllResponse(string json)
        {
            if (!TryUnwrapData(json, out var el))
                return null;

            if (TryGetProperty(el, "customArtifact", "custom_artifact", out var artifactEl))
                return ParseCustomArtifact(artifactEl);

            if (TryGetProperty(el, "dllEntry", "dll_entry", out var dllEl))
            {
                var dll = ParseExternalDll(dllEl);
                return ExternalDllToCustomArtifact(dll);
            }

            if (el.ValueKind == JsonValueKind.Object &&
                (el.TryGetProperty("sha256", out _) || el.TryGetProperty("fileName", out _) || el.TryGetProperty("file_name", out _)))
                return ParseCustomArtifact(el);

            return null;
        }

        private static ModPackExternalDll? ParseUploadExternalDllResponse(string json)
        {
            var legacy = TryDeserialize<UploadDllApiResponse>(json);
            if (legacy?.DllEntry != null)
                return legacy.DllEntry;

            if (!TryUnwrapData(json, out var el))
                return null;

            if (TryGetProperty(el, "dllEntry", "dll_entry", out var dllEl))
                return ParseExternalDll(dllEl);

            if (TryGetProperty(el, "customArtifact", "custom_artifact", out var artifactEl))
                return CustomArtifactToExternalDll(ParseCustomArtifact(artifactEl));

            if (el.ValueKind == JsonValueKind.Object &&
                (el.TryGetProperty("sha256", out _) || el.TryGetProperty("fileName", out _) || el.TryGetProperty("file_name", out _)))
                return ParseExternalDll(el);

            return null;
        }

        private static ModPackCustomArtifact? ParseCustomArtifactResponse(string json)
        {
            if (!TryUnwrapData(json, out var el))
                return null;

            if (TryGetProperty(el, "customArtifact", "custom_artifact", out var artifactEl))
                return ParseCustomArtifact(artifactEl);

            if (el.ValueKind == JsonValueKind.Object &&
                (el.TryGetProperty("artifactId", out _) || el.TryGetProperty("artifact_id", out _) || el.TryGetProperty("id", out _)))
                return ParseCustomArtifact(el);

            return null;
        }

        private static ModPackArtifactStatusResult ParseArtifactStatusResponse(string json)
        {
            if (!TryUnwrapData(json, out var el))
                return StatusError("INVALID_RESPONSE", "Invalid artifact status response.");

            ModPackExternalDll? dllEntry = null;
            ModPackCustomArtifact? customArtifact = null;

            if (TryGetProperty(el, "dllEntry", "dll_entry", out var dllEl))
                dllEntry = ParseExternalDll(dllEl);

            if (TryGetProperty(el, "customArtifact", "custom_artifact", out var artifactEl))
                customArtifact = ParseCustomArtifact(artifactEl);
            else if (el.ValueKind == JsonValueKind.Object &&
                (el.TryGetProperty("artifactId", out _) || el.TryGetProperty("artifact_id", out _)))
                customArtifact = ParseCustomArtifact(el);

            var status = GetString(el, "status", "vtStatus", "vt_status")
                ?? customArtifact?.Status
                ?? dllEntry?.VtStatus
                ?? "unknown";

            return new ModPackArtifactStatusResult
            {
                Success = true,
                Status = status,
                DownloadAvailable = GetBool(el, "downloadAvailable", "download_available") ||
                    string.Equals(status, "clean", StringComparison.OrdinalIgnoreCase),
                DllEntry = dllEntry,
                CustomArtifact = customArtifact
            };
        }

        private static ModPackFinalizeResult ParseFinalizeResponse(string json)
        {
            if (!TryUnwrapData(json, out var el))
                return new ModPackFinalizeResult { Success = false, ErrorCode = "INVALID_RESPONSE" };

            return new ModPackFinalizeResult
            {
                Success = true,
                Status = GetString(el, "status") ?? "unknown",
                Installable = GetBool(el, "installable"),
                ShareUrl = GetString(el, "shareUrl", "share_url"),
                DeepLink = GetString(el, "deepLink", "deep_link")
            };
        }

        private static ModPackCustomArtifact ExternalDllToCustomArtifact(ModPackExternalDll dll) => new()
        {
            ArtifactId = string.IsNullOrWhiteSpace(dll.Sha256) ? dll.Id.ToString() : dll.Sha256,
            SourceKind = "uploaded_dll",
            ModType = "dll",
            DisplayName = dll.FileName,
            FileName = dll.FileName,
            Sha256 = dll.Sha256,
            FileSize = dll.FileSize,
            Status = dll.VtStatus,
            VtPermalink = dll.VtPermalink,
            DownloadUrl = dll.DownloadUrl,
            DllInstallPath = "BepInEx/plugins"
        };

        private static ModPackExternalDll CustomArtifactToExternalDll(ModPackCustomArtifact artifact) => new()
        {
            FileName = artifact.FileName,
            Sha256 = artifact.Sha256,
            FileSize = artifact.FileSize,
            VtStatus = artifact.Status,
            VtPermalink = artifact.VtPermalink,
            DownloadUrl = artifact.DownloadUrl,
            DllInstallPath = artifact.DllInstallPath
        };

        private static bool TryUnwrapData(string json, out JsonElement element)
        {
            element = default;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("data", out var dataEl))
                    element = dataEl.Clone();
                else
                    element = root.Clone();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetProperty(JsonElement el, string name1, string name2, out JsonElement value)
        {
            if (el.TryGetProperty(name1, out value)) return true;
            if (el.TryGetProperty(name2, out value)) return true;
            value = default;
            return false;
        }

        internal static bool TryReadAmongVersionFromMetadata(JsonElement? metadata, out string amongVersion)
        {
            amongVersion = string.Empty;
            if (metadata is not { ValueKind: JsonValueKind.Object } meta)
                return false;

            var value = GetString(meta, "amongVersion", "among_version");
            if (string.IsNullOrWhiteSpace(value))
                return false;

            amongVersion = value.Trim();
            return true;
        }

        /// <summary>Tylko "legacy"/"ownerToken" (case-insensitive), znormalizowane do kanonicznej wartości; inne → null.</summary>
        private static string? NormalizeOwnershipMode(string? value)
        {
            if (string.Equals(value, "ownerToken", StringComparison.OrdinalIgnoreCase))
                return "ownerToken";
            if (string.Equals(value, "legacy", StringComparison.OrdinalIgnoreCase))
                return "legacy";
            return null;
        }

        private static string? GetString(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                    return prop.GetString();
            }
            return null;
        }

        private static int GetInt(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (!el.TryGetProperty(name, out var prop))
                    continue;
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n))
                    return n;
            }
            return 0;
        }

        private static long GetLong(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (!el.TryGetProperty(name, out var prop))
                    continue;
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var n))
                    return n;
            }
            return 0;
        }

        private static bool GetBool(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (!el.TryGetProperty(name, out var prop))
                    continue;
                if (prop.ValueKind == JsonValueKind.True) return true;
                if (prop.ValueKind == JsonValueKind.False) return false;
            }
            return false;
        }

        private static bool? GetNullableBool(JsonElement el, params string[] names)
        {
            foreach (var name in names)
            {
                if (!el.TryGetProperty(name, out var prop))
                    continue;
                if (prop.ValueKind == JsonValueKind.True) return true;
                if (prop.ValueKind == JsonValueKind.False) return false;
            }
            return null;
        }

        private static T? TryDeserialize<T>(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch
            {
                return default;
            }
        }

        private sealed class ApiErrorBody
        {
            [JsonPropertyName("code")]
            public string? Code { get; set; }

            [JsonPropertyName("message")]
            public string? Message { get; set; }
        }

        private sealed class ApiErrorResponse
        {
            public string? ErrorCode { get; set; }

            [JsonPropertyName("error")]
            public string? Error { get; set; }

            public string? Message { get; set; }

            public string? DisplayMessage => Error ?? Message ?? ErrorCode;
        }

        private sealed class CreatePackApiResponse
        {
            public bool Success { get; set; }
            public string? PackId { get; set; }
            public string? PackCode { get; set; }
            public string? ShareUrl { get; set; }
            public string? DeepLink { get; set; }
            public DateTimeOffset? ExpiresAt { get; set; }
        }

        private sealed class GetPackApiResponse
        {
            public bool Success { get; set; }
            public ModPack? Pack { get; set; }
        }

        private sealed class ListPacksApiResponse
        {
            public bool Success { get; set; }
            public List<ModPackListEntry> Packs { get; set; } = new();
        }

        private sealed class UploadDllApiResponse
        {
            public bool Success { get; set; }
            public ModPackExternalDll? DllEntry { get; set; }
        }
    }
}
