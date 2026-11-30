namespace SUSModder.Core.Models;

/// <summary>
/// Result of checking whether a managed modpack instance has the wrong Among Us version.
/// </summary>
public sealed class ModPackRepairCheckResult
{
    /// <summary>True only for an exact installed mod version with a known, different required Among Us version.</summary>
    public bool NeedsRepair { get; init; }

    /// <summary>True when the current target and every manifest entry passed repair preflight.</summary>
    public bool CanRepair { get; init; }

    /// <summary>Stable error code for localization; null when no error was reported.</summary>
    public string? ErrorCode { get; init; }

    public string? InstanceId { get; init; }
    public string? FullModVersion { get; init; }
    public string? InstalledAmongVersion { get; init; }
    public string? RequiredAmongVersion { get; init; }

    /// <summary>
    /// Opaque value binding consent to the checked manifest and target. Pass it unchanged to RepairAsync.
    /// </summary>
    public string? CheckToken { get; init; }
}
