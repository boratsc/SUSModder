using System;
using System.Diagnostics;

namespace SUSModder.Services;

public static class OfficialDiscordHub
{
    public const string Url = "https://discord.gg/YRcbKPj6VS";

    public static void Open()
    {
        Desktop.OpenUrl(Url);
    }
}
