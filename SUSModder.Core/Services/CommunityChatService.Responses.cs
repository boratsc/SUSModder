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
