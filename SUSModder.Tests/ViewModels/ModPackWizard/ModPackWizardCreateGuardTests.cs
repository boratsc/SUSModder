using SUSModder.ViewModels.ModPackWizard;

namespace SUSModder.Tests.ViewModels.ModPackWizard;

/// <summary>
/// Testy strażnika ponawiania CreatePack: niepewna porażka (sieć/5xx/odpowiedź nie do
/// odczytu) NIE może prowadzić do automatycznego drugiego POST-a bez sprawdzenia listy.
/// </summary>
public class ModPackWizardCreateGuardTests
{
    [Theory]
    [InlineData("PACK_LIMIT_REACHED")]
    [InlineData("PACK_DELETED")]
    [InlineData("INVALID_CREATOR_HASH")]
    [InlineData("BAD_REQUEST")]
    [InlineData("UNAUTHORIZED")]
    [InlineData("FORBIDDEN")]
    [InlineData("PAYLOAD_TOO_LARGE")]
    public void DefiniteRejections_DoNotRequireProbe(string code)
    {
        Assert.True(ModPackWizardCreateGuard.IsDefiniteRejection(code));
        Assert.False(ModPackWizardCreateGuard.RequiresProbeBeforeRetry(code));
    }

    [Theory]
    [InlineData("NETWORK_ERROR")]
    [InlineData("INVALID_RESPONSE")]
    [InlineData("INTERNAL SERVER ERROR")]
    [InlineData("GATEWAY_TIMEOUT")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SOMETHING_UNKNOWN")]
    public void UncertainFailures_RequireProbeBeforeRetry(string? code)
    {
        Assert.False(ModPackWizardCreateGuard.IsDefiniteRejection(code));
        Assert.True(ModPackWizardCreateGuard.RequiresProbeBeforeRetry(code));
    }
}
