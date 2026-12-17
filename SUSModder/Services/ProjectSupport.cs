using System;
using System.Diagnostics;

namespace SUSModder.Services;

/// <summary>
/// Dobrowolne wsparcie projektu (suppi.pl) — jedna stała URL i helper otwierania.
/// </summary>
public static class ProjectSupport
{
    public const string SuppiUrl = "https://suppi.pl/susmodder";

    public static void Open()
    {
        Desktop.OpenUrl(SuppiUrl);
    }
}
