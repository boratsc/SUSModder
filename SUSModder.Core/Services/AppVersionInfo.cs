using System;

namespace SUSModder.Core.Services;

public static class AppVersionInfo
{
    public static string GetAppVersion()
    {
        try
        {
            return new UserSettingsService().LoadAppVersion().CurrentVersion;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error loading app version: {ex.Message}");
            return "Nieznana";
        }
    }
}
