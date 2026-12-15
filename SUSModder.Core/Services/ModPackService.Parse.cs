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
    }
}
