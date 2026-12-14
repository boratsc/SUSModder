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
    }
}
