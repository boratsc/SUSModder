using System;
using System.Collections.Generic;
using System.Linq;

namespace SUSModder.ViewModels.ModPackWizard;

/// <summary>
/// Reguły ponawiania tworzenia zestawu online bez duplikatu po niepewnej odpowiedzi serwera.
/// Nie zmienia backendu: te reguły rozstrzygają wyłącznie, czy ponowienie żądania jest bezpieczne.
/// </summary>
public static class ModPackWizardCreateGuard
{
    /// <summary>
    /// Błędy jednoznacznie oznaczające, że serwer NA PEWNO nie utworzył paczki.
    /// Wszystko inne (sieć, 5xx, nieoczekiwana odpowiedź, nieczytelny kod) jest niepewne —
    /// przed ponowieniem trzeba sprawdzić listę istniejących zestawów.
    /// </summary>
    public static bool IsDefiniteRejection(string? errorCode)
    {
        if (string.IsNullOrWhiteSpace(errorCode))
            return false;

        return errorCode.Equals("PACK_LIMIT_REACHED", StringComparison.OrdinalIgnoreCase)
            // SUS-95: zestaw z tego klucza idempotencji został usunięty; kolejna próba dostaje nowy klucz.
            || errorCode.Equals("PACK_DELETED", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("INVALID_CREATOR_HASH", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("BAD_REQUEST", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("BadRequest", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("UNAUTHORIZED", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("Unauthorized", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("FORBIDDEN", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("Forbidden", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("VALIDATION_FAILED", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("INVALID_ARGUMENT", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("PAYLOAD_TOO_LARGE", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("RequestEntityTooLarge", StringComparison.OrdinalIgnoreCase)
            || errorCode.Equals("UnsupportedMediaType", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Czy ponowienie musi najpierw zweryfikować, czy serwer już utworzył zestaw.</summary>
    public static bool RequiresProbeBeforeRetry(string? errorCode) => !IsDefiniteRejection(errorCode);

}
