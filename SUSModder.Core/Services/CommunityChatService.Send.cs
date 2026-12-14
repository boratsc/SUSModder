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
    public sealed partial class CommunityChatService
    {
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
    }
}
