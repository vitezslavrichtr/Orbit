using System.Reflection;

namespace Orbit.App.Services.Discord;

/// <summary>Shared footer text for every Discord embed Orbit sends (bot DMs and the webhook
/// alike) — reads the version straight off the assembly, exactly like InfoView's About page, so
/// it can never drift from the app's actual version or need a manual edit on release.</summary>
internal static class DiscordFooter
{
    public static readonly string Text = BuildText();

    private static string BuildText()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        var versionText = version is null ? "v?" : $"v{version.Major}.{version.Minor}.{version.Build}";
        return $"Orbit — CS2 Arbitrage Scanner • {versionText}";
    }
}
