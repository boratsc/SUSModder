using SUSModder.Core.Diagnostics;
using System;

namespace SUSModder.Core.Services;

public static class AppVersionInfo
{
    public static string GetAppVersion()
    {
        try
        {
            var version = new UserSettingsService().LoadAppVersion().CurrentVersion;
            return string.IsNullOrWhiteSpace(version) ? "Nieznana" : version;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"Error loading app version: {ex.Message}");
            return "Nieznana";
        }
    }
}
