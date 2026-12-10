namespace SUSModder.Core.Api;

/// <summary>
/// Jedno źródło domyślnego adresu API v2 używanego wyłącznie jako fallback,
/// gdy w konfiguracji brak klucza ApiV2BaseUrl. Nie zmienia wyboru adresu
/// ani reguł zaufania — to ta sama wartość, co wcześniej w pięciu miejscach.
/// </summary>
internal static class ApiV2Defaults
{
    internal const string BaseUrl = "https://susmodder.app/api/v2";
}
