using System;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services
{
    public sealed partial class CommunityChatService : ICommunityChatService
    {
        // ── Parsowanie odpowiedzi ────────────────────────────────────────────

        /// <summary>
        /// Rozbija odpowiedź API na bezpieczną, znormalizowaną strukturę.
        /// Kody i komunikaty pochodzące z odpowiedzi są traktowane jako dane nieufne:
        /// kod jest dopuszczany tylko wtedy, gdy pasuje do bezpiecznego wzorca,
        /// komunikat jest oczyszczany z znaków sterujących i skracany.
        /// </summary>
        private static ChatEnvelope ParseEnvelope(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return new ChatEnvelope { IsValidJson = false };

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return new ChatEnvelope { IsValidJson = false };
            }

            using (document)
            {
                var root = document.RootElement.Clone();

                JsonElement? data = null;
                if (root.ValueKind == JsonValueKind.Object &&
                    TryGetProperty(root, "data", out var dataElement) &&
                    dataElement.ValueKind == JsonValueKind.Object)
                {
                    data = dataElement.Clone();
                }

                // Flaga sukcesu: root + zagnieżdżone "data". Fałsz w dowolnym miejscu oznacza porażkę.
                bool? success = null;
                var rootSuccess = ReadBool(root, "success");
                if (rootSuccess.HasValue)
                    success = rootSuccess;

                if (data is { } dataObject)
                {
                    var nestedSuccess = ReadBool(dataObject, "success");
                    if (nestedSuccess == false)
                        success = false;
                    else if (nestedSuccess.HasValue && success is null)
                        success = nestedSuccess;
                }

                string? errorCode = null;
                string? errorMessage = null;
                var hasFailure = success == false;

                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetProperty(root, "error", out var errorElement) && errorElement.ValueKind != JsonValueKind.Null)
                    {
                        hasFailure = true;
                        if (errorElement.ValueKind == JsonValueKind.String)
                        {
                            errorCode = NormalizeErrorCode(errorElement.GetString());
                        }
                        else
                        {
                            errorCode = NormalizeErrorCode(ReadString(errorElement, "code") ?? ReadString(errorElement, "errorCode"));
                            errorMessage = SanitizeText(ReadString(errorElement, "message") ?? ReadString(errorElement, "detail"));
                        }
                    }

                    var rootErrorCode = ReadString(root, "errorCode");
                    if (!string.IsNullOrWhiteSpace(rootErrorCode))
                    {
                        hasFailure = true;
                        errorCode ??= NormalizeErrorCode(rootErrorCode);
                        errorMessage ??= SanitizeText(ReadString(root, "message"));
                    }

                    if (success == false)
                    {
                        errorCode ??= NormalizeErrorCode(ReadString(root, "code"));
                        errorMessage ??= SanitizeText(ReadString(root, "message"));
                    }
                }

                if (data is { } nested)
                {
                    if (TryGetProperty(nested, "error", out var nestedError) && nestedError.ValueKind != JsonValueKind.Null)
                    {
                        hasFailure = true;
                        if (nestedError.ValueKind == JsonValueKind.String)
                        {
                            errorCode ??= NormalizeErrorCode(nestedError.GetString());
                        }
                        else
                        {
                            errorCode ??= NormalizeErrorCode(ReadString(nestedError, "code") ?? ReadString(nestedError, "errorCode"));
                            errorMessage ??= SanitizeText(ReadString(nestedError, "message"));
                        }
                    }

                    var nestedErrorCode = ReadString(nested, "errorCode");
                    if (!string.IsNullOrWhiteSpace(nestedErrorCode))
                    {
                        hasFailure = true;
                        errorCode ??= NormalizeErrorCode(nestedErrorCode);
                        errorMessage ??= SanitizeText(ReadString(nested, "message"));
                    }
                }

                var entryId = ReadEntryId(root, data);
                var moderationWarning = ReadBool(root, "moderationWarning")
                    ?? (data is { } warningHolder ? ReadBool(warningHolder, "moderationWarning") : null);
                var expiresAt = ReadTimestamp(root, "expiresAt")
                    ?? (data is { } expiresHolder ? ReadTimestamp(expiresHolder, "expiresAt") : null);

                return new ChatEnvelope
                {
                    IsValidJson = true,
                    Root = root,
                    Data = data,
                    Success = success,
                    HasFailure = hasFailure,
                    ErrorCode = errorCode,
                    ErrorMessage = errorMessage,
                    EntryId = entryId,
                    ModerationWarning = moderationWarning,
                    ExpiresAt = expiresAt,
                    RootDeleted = ReadBool(root, "deleted"),
                    NestedDeleted = data is { } nestedDeleted ? ReadBool(nestedDeleted, "deleted") : null,
                    RootRemoved = ReadBool(root, "removed"),
                    NestedRemoved = data is { } nestedRemoved ? ReadBool(nestedRemoved, "removed") : null,
                    RootReported = ReadBool(root, "reported"),
                    NestedReported = data is { } nestedReported ? ReadBool(nestedReported, "reported") : null,
                    IsRecognized = LooksLikeKnownEnvelope(root, data)
                };
            }
        }

        /// <summary>
        /// Dopuszcza kod błędu tylko w bezpiecznym wzorcu (ASCII, litery/cyfry/underscore, do 64 znaków).
        /// Wszystko inne jest odrzucane — kod nigdy nie zawiera znaków sterujących ani treści z serwera.
        /// </summary>
        private static string? NormalizeErrorCode(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var trimmed = raw.Trim();
            if (trimmed.Length > 64)
                return null;

            if (!char.IsAsciiLetter(trimmed[0]))
                return null;

            foreach (var c in trimmed)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '_')
                    return null;
            }

            return trimmed.ToUpperInvariant();
        }

        /// <summary>
        /// Kod błędu dopuszczony do zapisu w logu — wyłącznie z białej listy.
        /// Pozostałe wartości są zapisywane jako "UNKNOWN" (do logu nie trafia surowe pole odpowiedzi).
        /// </summary>
        private static string SafeLogToken(string? code) =>
            code is not null && KnownSafeErrorCodes.Contains(code) ? code : "UNKNOWN";

        /// <summary>
        /// Kod błędu przekazywany do UI. Zwracany jest wyłącznie kod znany i bezpieczny
        /// (biała listka); kod z odpowiedzi serwera spoza listy jest zastępowany kodem domyślnym
        /// dla danego statusu — UI nigdy nie musi obsługiwać dowolnych ciągów z serwera.
        /// </summary>
        private static string ResolveErrorCode(string? rawCode, CommunityChatStatus status)
        {
            var normalized = NormalizeErrorCode(rawCode);
            if (normalized is not null && KnownSafeErrorCodes.Contains(normalized))
                return normalized;

            return DefaultCodeFor(status);
        }

        /// <summary>Usuwa znaki sterujące i skraca komunikat techniczny.</summary>
        private static string? SanitizeText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (!char.IsControl(c))
                    builder.Append(c);
            }

            var sanitized = builder.ToString().Trim();
            if (sanitized.Length == 0)
                return null;

            return sanitized.Length > 200 ? sanitized[..200] : sanitized;
        }

        private static bool LooksLikeKnownEnvelope(JsonElement root, JsonElement? data)
        {
            if (root.ValueKind == JsonValueKind.Array)
                return true;

            if (root.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var key in KnownEnvelopeKeys)
            {
                if (TryGetProperty(root, key, out _))
                    return true;
            }

            if (data is { } dataObject)
            {
                foreach (var key in KnownEnvelopeKeys)
                {
                    if (TryGetProperty(dataObject, key, out _))
                        return true;
                }
            }

            return false;
        }

        private static string? ReadEntryId(JsonElement root, JsonElement? data)
        {
            var id = ReadString(root, "id") ?? ReadString(root, "entryId") ?? ReadString(root, "messageId");
            if (!string.IsNullOrWhiteSpace(id))
                return id;

            if (data is { } dataObject)
            {
                id = ReadString(dataObject, "id") ?? ReadString(dataObject, "entryId") ?? ReadString(dataObject, "messageId");
            }

            return string.IsNullOrWhiteSpace(id) ? null : id;
        }

        private List<CommunityChatMessage>? ParseEntries(
            ChatEnvelope envelope,
            out string? errorCode,
            out string? errorMessage)
        {
            errorCode = null;
            errorMessage = null;

            var root = envelope.Root;

            JsonElement? array = null;

            if (root.ValueKind == JsonValueKind.Array)
            {
                array = root;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in EntryArrayNames)
                {
                    if (TryGetProperty(root, name, out var element) && element.ValueKind == JsonValueKind.Array)
                    {
                        array = element;
                        break;
                    }
                }

                if (array is null && TryGetProperty(root, "data", out var rawData))
                {
                    if (rawData.ValueKind == JsonValueKind.Array)
                    {
                        array = rawData;
                    }
                    else if (rawData.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var name in EntryArrayNames)
                        {
                            if (TryGetProperty(rawData, name, out var element) && element.ValueKind == JsonValueKind.Array)
                            {
                                array = element;
                                break;
                            }
                        }
                    }
                }
            }

            if (array is null)
            {
                errorCode = CommunityChatErrorCodes.ProtocolError;
                errorMessage = "Unexpected response envelope.";
                return null;
            }

            var messages = new List<CommunityChatMessage>();
            var malformedCount = 0;

            foreach (var element in array.Value.EnumerateArray())
            {
                var message = ParseEntry(element);
                if (message?.IsComplete == true)
                {
                    messages.Add(message);
                    continue;
                }

                // Wpis o innym typie (np. legacy "code") jest odfiltrowany świadomie —
                // nie jest błędem protokołu. Brak id/content to już wadliwy wpis.
                if (!IsForeignEntryType(element))
                    malformedCount++;
            }

            // An incomplete snapshot must not erase existing UI history or masquerade as an empty chat.
            if (malformedCount > 0)
            {
                errorCode = CommunityChatErrorCodes.ProtocolError;
                errorMessage = "Malformed entries in response.";
                return null;
            }

            return messages;
        }

        /// <summary>Czy wpis ma typ inny niż "message" (np. legacy wpis z kodem lobby).</summary>
        private static bool IsForeignEntryType(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return false;

            var type = ReadString(element, "type");
            return type is not null
                && !type.Equals(CommunityChatConstants.EntryType, StringComparison.OrdinalIgnoreCase);
        }

        private CommunityChatMessage? ParseEntry(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;

            var id = ReadString(element, "id") ?? ReadString(element, "entryId") ?? ReadString(element, "messageId");
            if (string.IsNullOrWhiteSpace(id))
                return null;

            var content = ReadString(element, "content") ?? ReadString(element, "text") ?? ReadString(element, "body");
            if (content is null)
                return null;

            var type = ReadString(element, "type");
            if (type is not null && !type.Equals(CommunityChatConstants.EntryType, StringComparison.OrdinalIgnoreCase))
                return null;

            // Never infer permission from the author ID, nickname, or a locally sent message ID.
            var isOwn = ReadBool(element, "isOwn") ?? ReadBool(element, "own") ?? false;
            var canDelete = ReadBool(element, "canDelete") ?? false;

            return new CommunityChatMessage
            {
                Id = id,
                Content = content,
                PublishedAt = ReadTimestamp(element, "publishedAt") ?? ReadTimestamp(element, "createdAt"),
                ExpiresAt = ReadTimestamp(element, "expiresAt"),
                IsOwn = isOwn,
                CanDelete = canDelete,
                Author = ReadAuthor(element)
            };
        }

        private static CommunityChatAuthor? ReadAuthor(JsonElement element)
        {
            if (!TryGetProperty(element, "author", out var author) || author.ValueKind != JsonValueKind.Object ||
                !TryGetProperty(author, "nickname", out var nickname) || nickname.ValueKind != JsonValueKind.Object)
                return null;
            var id = ReadAuthorString(author, "id");
            var pl = ReadAuthorString(nickname, "pl");
            var en = ReadAuthorString(nickname, "en");
            if (string.IsNullOrWhiteSpace(id) || !IsSafeNickname(pl) || !IsSafeNickname(en)) return null;
            return new CommunityChatAuthor(id, new CommunityChatNickname(pl!, en!));
        }

        private static string? ReadAuthorString(JsonElement element, string field) =>
            TryGetProperty(element, field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;

        private static bool IsSafeNickname(string? name) => !string.IsNullOrWhiteSpace(name) &&
            !name.Any(c => char.IsControl(c) || c is '\u061c' or '\u200e' or '\u200f' or
                >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');

        /// <summary>Deduplikacja po ID + porządek chronologiczny (najstarsze na początku).</summary>
        private static List<CommunityChatMessage> NormalizeMessages(List<CommunityChatMessage> messages)
        {
            var byId = new Dictionary<string, CommunityChatMessage>(StringComparer.Ordinal);

            foreach (var message in messages)
            {
                if (!byId.TryGetValue(message.Id, out var existing))
                {
                    byId[message.Id] = message;
                    continue;
                }

                // Duplikat ID — zachowujemy wersję z uzupełnionym czasem publikacji.
                if (existing.PublishedAt is null && message.PublishedAt is not null)
                    byId[message.Id] = message with { PublishedAt = message.PublishedAt };
            }

            var result = byId.Values.ToList();
            result.Sort(static (left, right) =>
            {
                var leftTime = left.PublishedAt?.UtcDateTime ?? DateTimeOffset.MaxValue.UtcDateTime;
                var rightTime = right.PublishedAt?.UtcDateTime ?? DateTimeOffset.MaxValue.UtcDateTime;

                var comparison = leftTime.CompareTo(rightTime);
                return comparison != 0
                    ? comparison
                    : string.CompareOrdinal(left.Id, right.Id);
            });

            return result;
        }

        /// <summary>Odrzuca wiadomości po terminie wygaśnięcia (TTL).</summary>
        private static List<CommunityChatMessage> FilterExpiredMessages(
            List<CommunityChatMessage> messages,
            DateTimeOffset now)
        {
            if (messages.Count == 0)
                return messages;

            var result = new List<CommunityChatMessage>(messages.Count);
            foreach (var message in messages)
            {
                if (message.ExpiresAt is { } expires && expires <= now)
                    continue;

                result.Add(message);
            }

            return result;
        }

        /// <summary>Trzyma najwyżej <paramref name="limit"/> najnowszych wiadomości (lista posortowana rosnąco).</summary>
        private static List<CommunityChatMessage> ClampMessages(List<CommunityChatMessage> messages, int limit)
        {
            if (limit <= 0)
                return new List<CommunityChatMessage>();

            if (messages.Count <= limit)
                return messages;

            return messages.GetRange(messages.Count - limit, limit);
        }

        /// <summary>
        /// Odczyt pola obiektu JSON. Najpierw dopasowanie dokładne, potem fallback
        /// bez rozróżniania wielkości liter — zgodnie z legacy (JsonSerializer z
        /// PropertyNameCaseInsensitive = true). Dzięki temu odpowiedzi backendu z polami
        /// PascalCase (np. "Id", "Content", "CreatedAt", "IsOwn") nie są cicho pomijane.
        /// </summary>
        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                value = default;
                return false;
            }

            if (element.TryGetProperty(name, out value))
                return true;

            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }

        private static string? ReadString(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var property))
                return null;

            return property.ValueKind switch
            {
                JsonValueKind.String => property.GetString(),
                JsonValueKind.Number => property.ToString(),
                _ => null
            };
        }

        private static bool? ReadBool(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var property))
                return null;

            return property.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.TryParse(property.GetString(), out var parsed) ? parsed : null,
                _ => null
            };
        }

        /// <summary>Czytanie znacznika czasu (ISO-8601 lub znacznik uniksowy).</summary>
        private static DateTimeOffset? ReadTimestamp(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var property) || property.ValueKind == JsonValueKind.Null)
                return null;

            if (property.ValueKind == JsonValueKind.String)
            {
                var text = property.GetString();
                if (string.IsNullOrWhiteSpace(text))
                    return null;

                return DateTimeOffset.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed)
                    ? parsed
                    : null;
            }

            if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var unix))
            {
                return unix > 100_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(unix)
                    : DateTimeOffset.FromUnixTimeSeconds(unix);
            }

            return null;
        }

        /// <summary>Znormalizowana, bezpieczna reprezentacja odpowiedzi API.</summary>
        private sealed class ChatEnvelope
        {
            /// <summary>Czy odpowiedź jest poprawnym JSON-em.</summary>
            public bool IsValidJson { get; init; }

            /// <summary>Korzeń odpowiedzi (sklonowany, niezależny od dokumentu).</summary>
            public JsonElement Root { get; init; }

            /// <summary>Zagnieżdżony obiekt "data" (jeżeli istnieje).</summary>
            public JsonElement? Data { get; init; }

            /// <summary>Łączna flaga sukcesu (root + data); null gdy nie występuje.</summary>
            public bool? Success { get; init; }

            /// <summary>Czy odpowiedź niesie sygnał porażki (success=false lub obiekt "error").</summary>
            public bool HasFailure { get; init; }

            /// <summary>Znormalizowany kod błędu (bezpieczny wzorzec) lub null.</summary>
            public string? ErrorCode { get; init; }

            /// <summary>Oczyszczony komunikat techniczny lub null.</summary>
            public string? ErrorMessage { get; init; }

            /// <summary>Identyfikator utworzonego wpisu (jeżeli serwer go zwrócił).</summary>
            public string? EntryId { get; init; }

            /// <summary>Flaga ostrzeżenia moderacji.</summary>
            public bool? ModerationWarning { get; init; }

            /// <summary>Czas wygaśnięcia utworzonego wpisu.</summary>
            public DateTimeOffset? ExpiresAt { get; init; }

            /// <summary>
            /// Flaga "deleted" w korzeniu odpowiedzi (null, gdy jej nie ma).
            /// </summary>
            public bool? RootDeleted { get; init; }

            /// <summary>Flaga "deleted" w zagnieżdżonym obiekcie "data".</summary>
            public bool? NestedDeleted { get; init; }

            /// <summary>Flaga "removed" w korzeniu odpowiedzi.</summary>
            public bool? RootRemoved { get; init; }

            /// <summary>Flaga "removed" w zagnieżdżonym obiekcie "data".</summary>
            public bool? NestedRemoved { get; init; }

            /// <summary>Flaga "reported" w korzeniu odpowiedzi.</summary>
            public bool? RootReported { get; init; }

            /// <summary>Flaga "reported" w zagnieżdżonym obiekcie "data".</summary>
            public bool? NestedReported { get; init; }

            /// <summary>Czy odpowiedź jawnie zaprzecza usunięciu wpisu (w korzeniu lub w "data").</summary>
            public bool HasNegativeDeleted => RootDeleted == false || NestedDeleted == false;

            /// <summary>Czy odpowiedź jawnie zaprzecza usunięciu wpisu (flaga "removed").</summary>
            public bool HasNegativeRemoved => RootRemoved == false || NestedRemoved == false;

            /// <summary>Czy odpowiedź jawnie zaprzecza przyjęciu zgłoszenia.</summary>
            public bool HasNegativeReported => RootReported == false || NestedReported == false;

            /// <summary>Czy odpowiedź potwierdza usunięcie wpisu.</summary>
            public bool HasPositiveDeleted => RootDeleted == true || NestedDeleted == true;

            /// <summary>Czy odpowiedź potwierdza usunięcie wpisu (flaga "removed").</summary>
            public bool HasPositiveRemoved => RootRemoved == true || NestedRemoved == true;

            /// <summary>Czy odpowiedź potwierdza przyjęcie zgłoszenia.</summary>
            public bool HasPositiveReported => RootReported == true || NestedReported == true;

            /// <summary>Czy odpowiedź ma rozpoznawalną umowę (a nie np. "{}" lub HTML).</summary>
            public bool IsRecognized { get; init; }
        }
    }
}
