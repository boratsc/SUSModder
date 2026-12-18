using Microsoft.Extensions.Configuration;

namespace SUSModder.Core.Api;

/// <summary>
/// SUSMODDER_API_V2_BASE_URL nadpisuje Configuration:ApiV2BaseUrl z appsettings.json. Dla testów UI E2E (SUS-92), które
/// kierują aplikację na lokalny pośrednik wstrzykujący błędy backendu; bez zmiennej konfiguracja jest bez zmian.
/// </summary>
public static class ApiV2BaseUrlOverride
{
    public const string EnvironmentVariable = "SUSMODDER_API_V2_BASE_URL";

    public static IConfigurationBuilder AddApiV2BaseUrlOverride(this IConfigurationBuilder builder, string? value = null)
    {
        value ??= Environment.GetEnvironmentVariable(EnvironmentVariable);
        return string.IsNullOrWhiteSpace(value)
            ? builder
            : builder.AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ApiV2BaseUrl"] = value });
    }
}
