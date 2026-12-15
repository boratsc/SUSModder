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
    }
}
