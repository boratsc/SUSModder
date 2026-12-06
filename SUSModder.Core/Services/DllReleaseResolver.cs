using SUSModder.Core.Api;
using SUSModder.Core.Configuration;

namespace SUSModder.Core.Services;

public enum DllResolutionKind { Matched, NoCompatibleRelease, ServerUnavailable }

public sealed class DllResolution
{
    public DllResolutionKind Kind { get; init; }
    public ModConfiguration? PinnedConfig { get; init; }
    public string? Version { get; init; }
    public bool IsCurrent { get; init; }
    public string? Relation { get; init; }
    public string? Reason { get; init; }
}

public sealed class DllReleaseResolver(ISUSModderApiClient api)
{
    public async Task<DllResolution> ResolveAsync(ModConfiguration dllMod, string? targetAmongVersion,
        string platform, string? installedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dllMod);
        try
        {
            var response = await api.ResolveDllReleaseAsync(dllMod.Id, targetAmongVersion, platform, installedVersion, cancellationToken: ct);
            if (!response.IsSuccess)
                return new DllResolution { Kind = DllResolutionKind.ServerUnavailable };
            if (response.Data is null)
                return new DllResolution { Kind = DllResolutionKind.NoCompatibleRelease, Reason = response.Meta?.Reason, Relation = response.Meta?.Relation };
            if (string.IsNullOrWhiteSpace(response.Data.Version))
                return new DllResolution { Kind = DllResolutionKind.ServerUnavailable };
            return new DllResolution
            {
                Kind = DllResolutionKind.Matched,
                Version = response.Data.Version,
                PinnedConfig = ModVersionPinResolver.CloneForInstall(dllMod, response.Data.Version),
                IsCurrent = response.Data.IsCurrent,
                Reason = response.Meta?.Reason,
                Relation = response.Meta?.Relation
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new DllResolution { Kind = DllResolutionKind.ServerUnavailable };
        }
    }
}
