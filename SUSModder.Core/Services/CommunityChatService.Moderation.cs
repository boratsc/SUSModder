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
    }
}
