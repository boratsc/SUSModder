using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;
using SUSModder.Core.Validators;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Adapter globalnego komunikatora na istniejący klient API v2 (<see cref="ISUSModderApiClient"/>).
    ///
    /// Transport:
    /// - odczyt:  GET  chat?type=message&amp;modId=1&amp;limit=N
    /// - publikacja: POST chat  { "type": "message", "modId": 1, "content": "..." }
    /// - usuwanie: DELETE chat/{id}
    /// - zgłaszanie: POST chat/{id}/report
    ///
    /// Zasady:
    /// - stały <see cref="CommunityChatConstants.ChannelModId"/> niezależny od wybranego moda;
    /// - rozróżnienie: sukces / pusta rozmowa / awaria sieci / auth / limit / błąd protokołu;
    /// - sukces publikacji wymaga kompletnego zapisanego wpisu z serwerowym autorem PL/EN;
    ///   niepewna odpowiedź → <see cref="CommunityChatStatus.ProtocolError"/> i **bez automatycznego ponowienia**
    ///   (ryzyko duplikatu);
    /// - sygnał porażki w odpowiedzi (success=false, obiekt "error") jest odrzucany w obu wariantach:
    ///   w korzeniu odpowiedzi i w zagnieżdżonym obiekcie "data";
    /// - błędy pochodzące z odpowiedzi serwera są traktowane jako dane nieufne: do logów trafiają wyłącznie
    ///   kody z białej listy, nigdy surowe pola odpowiedzi;
    /// - logowanie wyłącznie operacji, statusu i kodu błędu — bez treści wiadomości i bez body odpowiedzi.
    /// </summary>
    public sealed partial class CommunityChatService : ICommunityChatService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private static readonly string[] EntryArrayNames = { "entries", "messages", "items", "results" };

        /// <summary>Klucze rozpoznawanej umowy odpowiedzi API (odczyt, publikacja, moderacja).</summary>
        private static readonly string[] KnownEnvelopeKeys =
        {
            "success", "id", "data", "error", "errorCode", "entries", "messages", "items", "results",
            "expiresAt", "moderationWarning", "entryId", "messageId", "deleted", "reported", "removed"
        };

        /// <summary>
        /// Biała lista kodów, które mogą trafić do logu diagnostycznego.
        /// Każdy kod spoza listy jest zapisywany jako "UNKNOWN" — do logów nie trafiają
        /// żadne dowolne pola zwrócone przez serwer.
        /// </summary>
        private static readonly HashSet<string> KnownSafeErrorCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            // Kody klienckie
            CommunityChatErrorCodes.ContentTooShort,
            CommunityChatErrorCodes.ContentTooLong,
            CommunityChatErrorCodes.ContentContainsNewline,
            CommunityChatErrorCodes.ContentContainsControlCharacter,
            CommunityChatErrorCodes.DisallowedUrl,
            CommunityChatErrorCodes.TooManyLinks,
            CommunityChatErrorCodes.Unauthorized,
            CommunityChatErrorCodes.Forbidden,
            CommunityChatErrorCodes.RateLimited,
            CommunityChatErrorCodes.ServerError,
            CommunityChatErrorCodes.NetworkError,
            CommunityChatErrorCodes.ProtocolError,
            CommunityChatErrorCodes.Cancelled,
            CommunityChatErrorCodes.NotFound,
            CommunityChatErrorCodes.RequestFailed,
            CommunityChatErrorCodes.UnknownError,

            // Kody backendu (lobby) uznane za stabilny kontrakt
            "RATE_LIMITED",
            "DAILY_LIMIT_REACHED",
            "DUPLICATE_MESSAGE",
            "CONTENT_BLOCKED",
            "USER_BANNED",
            "INTERNAL_ERROR",
            "UNAUTHORIZED",
            "FORBIDDEN",
            "NOT_FOUND",
            "NOT_OWNER",
            "ALREADY_REPORTED",
            "MOD_NOT_FOUND",
            "VALIDATION_ERROR",
            "CHAT_TYPE_NOT_SUPPORTED",
            "CHAT_UNAVAILABLE",
            "CHAT_AUTHOR_UNAVAILABLE",
            "UNKNOWN_ERROR",
            "ENTRY_NOT_FOUND",
            "MESSAGE_NOT_FOUND",
            "ENTRY_EXPIRED",
            "INVALID_MOD_ID",
            "INVALID_LOBBY_CODE",
            "SPAM_DETECTED"
        };

        private readonly IDiagnosticsOutput _log;
        private readonly ISUSModderApiClient _apiClient;
        private readonly string _userHash;

        /// <summary>Serializuje odczyty — w MVP dopuszczalny jest jeden aktywny odczyt naraz.</summary>
        private readonly SemaphoreSlim _readGate = new(1, 1);

        /// <summary>ID wiadomości opublikowanych w bieżącej sesji (fallback dla własności, gdy serwer nie zwraca isOwn).</summary>

        public CommunityChatService(
            IConfiguration configuration,
            IDiagnosticsOutput log,
            IHardwareIdProvider hardwareIdProvider,
            ISUSModderApiClient? apiClient = null)
        {
            _ = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            var rawHash = (hardwareIdProvider ?? throw new ArgumentNullException(nameof(hardwareIdProvider)))
                .GetAnonymousUserHash();
            _userHash = AnonymousUserHash.EnsureValid(rawHash);
            if (!string.Equals(rawHash, _userHash, StringComparison.Ordinal))
                _log.Write($"[CommunityChat] userHash znormalizowany (len {rawHash?.Length ?? 0} → {_userHash.Length})");

            _apiClient = apiClient ?? SUSModderApiClientProvider.TryGetDefault()
                ?? new SUSModderApiClient(configuration, log);
        }

        /// <inheritdoc />
        public int ChannelModId => CommunityChatConstants.ChannelModId;

        // ═══════════════════════════════════════════════════════════════
        // Odczyt historii
        // ═══════════════════════════════════════════════════════════════

        /// <inheritdoc />
        public async Task<CommunityChatMessagesResult> GetMessagesAsync(
            int limit = CommunityChatLimits.MaxHistorySize,
            CancellationToken ct = default)
        {
            var clamped = Math.Clamp(limit, 1, CommunityChatLimits.MaxHistorySize);

            var query = new Dictionary<string, string?>
            {
                ["type"] = CommunityChatConstants.EntryType,
                ["modId"] = CommunityChatConstants.ChannelModId.ToString(CultureInfo.InvariantCulture),
                ["limit"] = clamped.ToString(CultureInfo.InvariantCulture)
            };

            var gateAcquired = false;
            try
            {
                await _readGate.WaitAsync(ct).ConfigureAwait(false);
                gateAcquired = true;

                using var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Get,
                    RelativePath = CommunityChatConstants.ResourcePath,
                    Query = query,
                    UserHash = _userHash,
                    IncludeAuthToken = true
                }, ct).ConfigureAwait(false);

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var envelope = ParseEnvelope(body);
                    var status = MapStatus(response.StatusCode);
                    _log.Write($"[CommunityChat] GET failed: HTTP {(int)response.StatusCode} status={status} code={SafeLogToken(envelope.ErrorCode)}");

                    return new CommunityChatMessagesResult
                    {
                        Status = status,
                        ErrorCode = ResolveErrorCode(envelope.ErrorCode, status),
                        ErrorMessage = envelope.ErrorMessage ?? DefaultMessageFor(status),
                        RetryAfterSeconds = ParseRetryAfter(response),
                        HttpStatusCode = (int)response.StatusCode
                    };
                }

                var envelopeOk = ParseEnvelope(body);
                if (!envelopeOk.IsValidJson)
                {
                    _log.Write("[CommunityChat] GET invalid response: malformed JSON");
                    return ProtocolErrorMessages((int)response.StatusCode);
                }

                // Sygnał porażki w odpowiedzi unieważnia wpisy, także gdy są poprawne.
                if (envelopeOk.HasFailure)
                {
                    _log.Write($"[CommunityChat] GET rejected by server: code={SafeLogToken(envelopeOk.ErrorCode)}");
                    return new CommunityChatMessagesResult
                    {
                        Status = CommunityChatStatus.RequestFailed,
                        ErrorCode = ResolveErrorCode(envelopeOk.ErrorCode, CommunityChatStatus.RequestFailed),
                        ErrorMessage = envelopeOk.ErrorMessage ?? DefaultMessageFor(CommunityChatStatus.RequestFailed),
                        HttpStatusCode = (int)response.StatusCode
                    };
                }

                var parsed = ParseEntries(envelopeOk, out var parseCode, out var parseMessage);
                if (parsed is null)
                {
                    _log.Write($"[CommunityChat] GET invalid response: code={SafeLogToken(parseCode)}");
                    return new CommunityChatMessagesResult
                    {
                        Status = CommunityChatStatus.ProtocolError,
                        ErrorCode = parseCode ?? CommunityChatErrorCodes.ProtocolError,
                        ErrorMessage = parseMessage ?? DefaultMessageFor(CommunityChatStatus.ProtocolError),
                        HttpStatusCode = (int)response.StatusCode
                    };
                }

                var messages = NormalizeMessages(parsed);
                messages = FilterExpiredMessages(messages, DateTimeOffset.UtcNow);
                messages = ClampMessages(messages, clamped);

                _log.Write($"[CommunityChat] GET ok: {messages.Count} wiadomości");

                return new CommunityChatMessagesResult
                {
                    Status = messages.Count == 0 ? CommunityChatStatus.Empty : CommunityChatStatus.Success,
                    Messages = messages,
                    HttpStatusCode = (int)response.StatusCode
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _log.Write("[CommunityChat] GET anulowane");
                return CancelledMessages();
            }
            catch (Exception ex)
            {
                _log.Write($"[CommunityChat] GET exception: {ex.GetType().Name}");
                return new CommunityChatMessagesResult
                {
                    Status = CommunityChatStatus.NetworkError,
                    ErrorCode = CommunityChatErrorCodes.NetworkError,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.NetworkError)
                };
            }
            finally
            {
                if (gateAcquired)
                    _readGate.Release();
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // Publikacja
        // ═══════════════════════════════════════════════════════════════

        /// <inheritdoc />
        public async Task<CommunityChatSendResult> SendMessageAsync(string content, CancellationToken ct = default)
        {
            var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);
            if (!isValid)
            {
                _log.Write($"[CommunityChat] POST odrzucone lokalnie: code={SafeLogToken(errorCode)}");
                return new CommunityChatSendResult
                {
                    Status = CommunityChatStatus.ValidationFailed,
                    ErrorCode = errorCode ?? CommunityChatErrorCodes.ContentTooShort,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.ValidationFailed)
                };
            }

            var normalized = CommunityChatMessageValidator.Normalize(content) ?? string.Empty;

            var payload = new Dictionary<string, object?>
            {
                ["type"] = CommunityChatConstants.EntryType,
                ["modId"] = CommunityChatConstants.ChannelModId,
                ["content"] = normalized
            };

            var json = JsonSerializer.Serialize(payload, JsonOptions);
            using var httpContent = new StringContent(json, Encoding.UTF8, "application/json");

            try
            {
                using var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = CommunityChatConstants.ResourcePath,
                    Content = httpContent,
                    UserHash = _userHash,
                    IncludeAuthToken = true
                }, ct).ConfigureAwait(false);

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var envelope = ParseEnvelope(body);
                    var status = MapStatus(response.StatusCode);
                    _log.Write($"[CommunityChat] POST failed: HTTP {(int)response.StatusCode} status={status} code={SafeLogToken(envelope.ErrorCode)}");

                    return new CommunityChatSendResult
                    {
                        Status = status,
                        ErrorCode = ResolveErrorCode(envelope.ErrorCode, status),
                        ErrorMessage = envelope.ErrorMessage ?? DefaultMessageFor(status),
                        RetryAfterSeconds = ParseRetryAfter(response),
                        HttpStatusCode = (int)response.StatusCode
                    };
                }

                var envelopeOk = ParseEnvelope(body);

                // 1) Odpowiedź musi być poprawnym JSON-em.
                if (!envelopeOk.IsValidJson)
                {
                    _log.Write("[CommunityChat] POST uncertain response: malformed JSON (no retry)");
                    return ProtocolErrorSend((int)response.StatusCode);
                }

                // 2) Sygnał porażki w odpowiedzi (root lub data) — nawet przy 2xx.
                if (envelopeOk.HasFailure)
                {
                    _log.Write($"[CommunityChat] POST rejected by server: code={SafeLogToken(envelopeOk.ErrorCode)}");
                    return new CommunityChatSendResult
                    {
                        Status = CommunityChatStatus.RequestFailed,
                        ErrorCode = ResolveErrorCode(envelopeOk.ErrorCode, CommunityChatStatus.RequestFailed),
                        ErrorMessage = envelopeOk.ErrorMessage ?? DefaultMessageFor(CommunityChatStatus.RequestFailed),
                        HttpStatusCode = (int)response.StatusCode
                    };
                }

                // 3) Rozpoznawalna umowa odpowiedzi.
                if (!envelopeOk.IsRecognized)
                {
                    _log.Write("[CommunityChat] POST uncertain response: unrecognized envelope (no retry)");
                    return ProtocolErrorSend((int)response.StatusCode);
                }

                // 4) Dodatnie potwierdzenie: success=true albo faktyczny ID wpisu.
                if (envelopeOk.Success != true && string.IsNullOrWhiteSpace(envelopeOk.EntryId))
                {
                    _log.Write("[CommunityChat] POST uncertain response: no success flag and no id (no retry)");
                    return ProtocolErrorSend((int)response.StatusCode);
                }

                // The server's persisted snapshot is authoritative, including author, time and permissions.
                var message = ParseEntry(envelopeOk.Data ?? envelopeOk.Root);
                if (message?.IsComplete != true)
                {
                    _log.Write("[CommunityChat] POST uncertain response: incomplete message (no retry)");
                    return ProtocolErrorSend((int)response.StatusCode);
                }

                return new CommunityChatSendResult
                {
                    Status = CommunityChatStatus.Success,
                    Message = message,
                    ModerationWarning = envelopeOk.ModerationWarning ?? false,
                    HttpStatusCode = (int)response.StatusCode
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _log.Write("[CommunityChat] POST anulowane");
                return new CommunityChatSendResult
                {
                    Status = CommunityChatStatus.Cancelled,
                    ErrorCode = CommunityChatErrorCodes.Cancelled,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.Cancelled)
                };
            }
            catch (Exception ex)
            {
                // Niepewna odpowiedź POST nie jest ponawiana automatycznie (ryzyko duplikatu).
                _log.Write($"[CommunityChat] POST exception: {ex.GetType().Name}");
                return new CommunityChatSendResult
                {
                    Status = CommunityChatStatus.NetworkError,
                    ErrorCode = CommunityChatErrorCodes.NetworkError,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.NetworkError)
                };
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // Moderacja: usuwanie i zgłaszanie
        // ═══════════════════════════════════════════════════════════════

        /// <inheritdoc />
        public async Task<CommunityChatModerationResult> DeleteMessageAsync(string messageId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.ValidationFailed,
                    ErrorCode = CommunityChatErrorCodes.RequestFailed,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.ValidationFailed)
                };
            }

            try
            {
                using var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Delete,
                    RelativePath = EntryPath(messageId),
                    UserHash = _userHash,
                    IncludeAuthToken = true
                }, ct).ConfigureAwait(false);

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    return BuildModerationFailure(response, body, "DELETE");

                var evaluated = EvaluateModerationResponse(response, body, "DELETE");
                if (!evaluated.IsSuccess)
                    return evaluated;

                _log.Write("[CommunityChat] DELETE ok");
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.Success,
                    HttpStatusCode = (int)response.StatusCode
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _log.Write("[CommunityChat] DELETE anulowane");
                return CancelledModeration();
            }
            catch (Exception ex)
            {
                _log.Write($"[CommunityChat] DELETE exception: {ex.GetType().Name}");
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.NetworkError,
                    ErrorCode = CommunityChatErrorCodes.NetworkError,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.NetworkError)
                };
            }
        }

        /// <inheritdoc />
        public async Task<CommunityChatModerationResult> ReportMessageAsync(
            string messageId,
            string? reason = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.ValidationFailed,
                    ErrorCode = CommunityChatErrorCodes.RequestFailed,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.ValidationFailed)
                };
            }

            var effectiveReason = string.IsNullOrWhiteSpace(reason)
                ? CommunityChatConstants.DefaultReportReason
                : reason.Trim();

            var json = JsonSerializer.Serialize(new { reason = effectiveReason }, JsonOptions);
            using var httpContent = new StringContent(json, Encoding.UTF8, "application/json");

            try
            {
                using var response = await _apiClient.SendAsync(new SusModderApiRequest
                {
                    Method = HttpMethod.Post,
                    RelativePath = $"{EntryPath(messageId)}/report",
                    Content = httpContent,
                    UserHash = _userHash,
                    IncludeAuthToken = true
                }, ct).ConfigureAwait(false);

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    return BuildModerationFailure(response, body, "REPORT");

                // Zgłoszenie może zwrócić 200 z success=false — wtedy zgłoszenie nie zostało przyjęte.
                var evaluated = EvaluateModerationResponse(response, body, "REPORT");
                if (!evaluated.IsSuccess)
                    return evaluated;

                _log.Write("[CommunityChat] REPORT ok");
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.Success,
                    HttpStatusCode = (int)response.StatusCode
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _log.Write("[CommunityChat] REPORT anulowane");
                return CancelledModeration();
            }
            catch (Exception ex)
            {
                _log.Write($"[CommunityChat] REPORT exception: {ex.GetType().Name}");
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.NetworkError,
                    ErrorCode = CommunityChatErrorCodes.NetworkError,
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.NetworkError)
                };
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // Pomocnicze
        // ═══════════════════════════════════════════════════════════════

        private static string EntryPath(string messageId) =>
            $"{CommunityChatConstants.ResourcePath}/{Uri.EscapeDataString(messageId)}";

        private CommunityChatModerationResult BuildModerationFailure(
            HttpResponseMessage response,
            string body,
            string operation)
        {
            var envelope = ParseEnvelope(body);
            var status = MapStatus(response.StatusCode);
            _log.Write($"[CommunityChat] {operation} failed: HTTP {(int)response.StatusCode} status={status} code={SafeLogToken(envelope.ErrorCode)}");

            return new CommunityChatModerationResult
            {
                Status = status,
                ErrorCode = ResolveErrorCode(envelope.ErrorCode, status),
                ErrorMessage = envelope.ErrorMessage ?? DefaultMessageFor(status),
                RetryAfterSeconds = ParseRetryAfter(response),
                HttpStatusCode = (int)response.StatusCode
            };
        }

        /// <summary>
        /// Ocena odpowiedzi 2xx dla operacji moderacyjnych (usunięcie, zgłoszenie).
        /// Sukces wymaga dodatniego potwierdzenia właściwego dla operacji:
        /// - wspólne potwierdzenie <c>success: true</c> (o ile nie ma jawnego "nie" dla operacji),
        /// - flaga operacji: <c>deleted</c>/<c>removed</c> dla DELETE, <c>reported</c> dla REPORT.
        /// Sam identyfikator wpisu NIE jest potwierdzeniem operacji moderacyjnej,
        /// a flaga innej operacji (np. "reported" w odpowiedzi na DELETE) nie potwierdza sukcesu.
        /// </summary>
        private CommunityChatModerationResult EvaluateModerationResponse(
            HttpResponseMessage response,
            string body,
            string operation)
        {
            // 204/205 No Content — brak treści jest tutaj potwierdzeniem wykonania operacji.
            if (response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.ResetContent)
            {
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.Success,
                    HttpStatusCode = (int)response.StatusCode
                };
            }

            var envelope = ParseEnvelope(body);

            if (!envelope.IsValidJson)
            {
                _log.Write($"[CommunityChat] {operation} uncertain response: malformed JSON (no retry)");
                return ProtocolErrorModeration((int)response.StatusCode);
            }

            if (envelope.HasFailure)
            {
                _log.Write($"[CommunityChat] {operation} rejected by server: code={SafeLogToken(envelope.ErrorCode)}");
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.RequestFailed,
                    ErrorCode = ResolveErrorCode(envelope.ErrorCode, CommunityChatStatus.RequestFailed),
                    ErrorMessage = envelope.ErrorMessage ?? DefaultMessageFor(CommunityChatStatus.RequestFailed),
                    HttpStatusCode = (int)response.StatusCode
                };
            }

            var isDelete = string.Equals(operation, "DELETE", StringComparison.Ordinal);

            // Jawne "nie" dla flagi właściwej dla operacji (w korzeniu lub w "data")
            // oznacza, że operacja nie została wykonana — mimo success:true.
            var hasNegativeFlag = isDelete
                ? envelope.HasNegativeDeleted || envelope.HasNegativeRemoved
                : envelope.HasNegativeReported;

            if (hasNegativeFlag)
            {
                _log.Write($"[CommunityChat] {operation} not confirmed: explicit negative operation flag");
                return new CommunityChatModerationResult
                {
                    Status = CommunityChatStatus.RequestFailed,
                    ErrorCode = ResolveErrorCode(null, CommunityChatStatus.RequestFailed),
                    ErrorMessage = DefaultMessageFor(CommunityChatStatus.RequestFailed),
                    HttpStatusCode = (int)response.StatusCode
                };
            }

            // Potwierdzenie: success:true (wspólne) albo flaga właściwa dla operacji.
            // Sam identyfikator wpisu ani flaga innej operacji nie potwierdzają sukcesu.
            var hasOperationFlag = isDelete
                ? envelope.HasPositiveDeleted || envelope.HasPositiveRemoved
                : envelope.HasPositiveReported;

            var isAcknowledged = envelope.Success == true || hasOperationFlag;

            if (!envelope.IsRecognized || !isAcknowledged)
            {
                _log.Write($"[CommunityChat] {operation} uncertain response: no operation-specific confirmation (no retry)");
                return ProtocolErrorModeration((int)response.StatusCode);
            }

            return new CommunityChatModerationResult
            {
                Status = CommunityChatStatus.Success,
                HttpStatusCode = (int)response.StatusCode
            };
        }

        private static CommunityChatMessagesResult ProtocolErrorMessages(int statusCode) => new()
        {
            Status = CommunityChatStatus.ProtocolError,
            ErrorCode = CommunityChatErrorCodes.ProtocolError,
            ErrorMessage = DefaultMessageFor(CommunityChatStatus.ProtocolError),
            HttpStatusCode = statusCode
        };

        private static CommunityChatSendResult ProtocolErrorSend(int statusCode) => new()
        {
            Status = CommunityChatStatus.ProtocolError,
            ErrorCode = CommunityChatErrorCodes.ProtocolError,
            ErrorMessage = DefaultMessageFor(CommunityChatStatus.ProtocolError),
            HttpStatusCode = statusCode
        };

        private static CommunityChatModerationResult ProtocolErrorModeration(int statusCode) => new()
        {
            Status = CommunityChatStatus.ProtocolError,
            ErrorCode = CommunityChatErrorCodes.ProtocolError,
            ErrorMessage = DefaultMessageFor(CommunityChatStatus.ProtocolError),
            HttpStatusCode = statusCode
        };

        private static CommunityChatMessagesResult CancelledMessages() => new()
        {
            Status = CommunityChatStatus.Cancelled,
            ErrorCode = CommunityChatErrorCodes.Cancelled,
            ErrorMessage = DefaultMessageFor(CommunityChatStatus.Cancelled)
        };

        private static CommunityChatModerationResult CancelledModeration() => new()
        {
            Status = CommunityChatStatus.Cancelled,
            ErrorCode = CommunityChatErrorCodes.Cancelled,
            ErrorMessage = DefaultMessageFor(CommunityChatStatus.Cancelled)
        };

        private static CommunityChatStatus MapStatus(HttpStatusCode statusCode) => (int)statusCode switch
        {
            401 => CommunityChatStatus.Unauthorized,
            403 => CommunityChatStatus.Forbidden,
            404 => CommunityChatStatus.NotFound,
            429 => CommunityChatStatus.RateLimited,
            >= 500 => CommunityChatStatus.ServerError,
            >= 400 => CommunityChatStatus.RequestFailed,
            _ => CommunityChatStatus.UnknownError
        };

        private static string DefaultCodeFor(CommunityChatStatus status) => status switch
        {
            CommunityChatStatus.Unauthorized => CommunityChatErrorCodes.Unauthorized,
            CommunityChatStatus.Forbidden => CommunityChatErrorCodes.Forbidden,
            CommunityChatStatus.RateLimited => CommunityChatErrorCodes.RateLimited,
            CommunityChatStatus.ServerError => CommunityChatErrorCodes.ServerError,
            CommunityChatStatus.NetworkError => CommunityChatErrorCodes.NetworkError,
            CommunityChatStatus.ProtocolError => CommunityChatErrorCodes.ProtocolError,
            CommunityChatStatus.Cancelled => CommunityChatErrorCodes.Cancelled,
            CommunityChatStatus.NotFound => CommunityChatErrorCodes.NotFound,
            CommunityChatStatus.RequestFailed => CommunityChatErrorCodes.RequestFailed,
            _ => CommunityChatErrorCodes.UnknownError
        };

        private static string DefaultMessageFor(CommunityChatStatus status) => status switch
        {
            CommunityChatStatus.ValidationFailed => "Message content rejected by client validation.",
            CommunityChatStatus.Unauthorized => "Missing or invalid authentication token.",
            CommunityChatStatus.Forbidden => "Operation not permitted.",
            CommunityChatStatus.RateLimited => "Too many requests. Retry later.",
            CommunityChatStatus.ServerError => "Server error. Try again later.",
            CommunityChatStatus.NetworkError => "Network unavailable.",
            CommunityChatStatus.ProtocolError => "Unexpected server response.",
            CommunityChatStatus.Cancelled => "Operation cancelled.",
            CommunityChatStatus.NotFound => "Message not found.",
            CommunityChatStatus.RequestFailed => "Request rejected by server.",
            _ => "Unknown error."
        };

        private static int? ParseRetryAfter(HttpResponseMessage response)
        {
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter is not null)
            {
                if (retryAfter.Delta is { } delta)
                    return (int)Math.Ceiling(Math.Max(0, delta.TotalSeconds));

                if (retryAfter.Date is { } date)
                {
                    var seconds = (date - DateTimeOffset.UtcNow).TotalSeconds;
                    return (int)Math.Ceiling(Math.Max(0, seconds));
                }
            }

            if (response.Headers.TryGetValues("Retry-After", out var values))
            {
                foreach (var value in values)
                {
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
                        return Math.Max(0, seconds);
                }
            }

            return null;
        }

    }
}
