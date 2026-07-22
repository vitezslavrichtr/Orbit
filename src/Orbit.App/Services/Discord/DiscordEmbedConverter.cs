using Discord;
using Orbit.Engine;

namespace Orbit.App.Services.Discord;

/// <summary>The one place an <see cref="EmbedContent"/> (pure, testable data) turns into an
/// actual Discord.Net wire type — kept separate from DiscordEmbedFormatter so that class stays
/// free of any Discord.Net dependency and is directly unit-testable.</summary>
internal static class DiscordEmbedConverter
{
    public static Embed ToDiscordEmbed(this EmbedContent content, string authorText = "Orbit", string? authorIconUrl = null)
    {
        var builder = new EmbedBuilder()
            .WithTitle(content.Title)
            .WithColor(new Color((uint)content.Color))
            .WithAuthor(authorText, authorIconUrl)
            .WithFooter(DiscordFooter.Text)
            .WithTimestamp(content.Timestamp);

        if (content.Description is not null) builder.WithDescription(content.Description);
        if (content.ThumbnailUrl is not null) builder.WithThumbnailUrl(content.ThumbnailUrl);
        if (content.Url is not null) builder.WithUrl(content.Url);
        foreach (var field in content.Fields) builder.AddField(field.Name, field.Value, field.Inline);

        // Deliberately a text field, not a Link button: Discord's Components API only allows
        // http/https/discord URLs on a Link button and throws (killing the whole send) on
        // anything else — and a CS2 inspect link is always steam://. And deliberately the BARE
        // url, not a masked "[Open in-game](url)" markdown link: Discord's masked-link renderer
        // apparently doesn't linkify non-http(s) schemes either (shows the literal brackets/url
        // as plain text instead) — but a bare, unmasked steam:// URL still gets auto-linkified.
        if (content.InspectUrl is not null) builder.AddField("🔍 Inspect", content.InspectUrl, false);

        return builder.Build();
    }
}
