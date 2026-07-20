using Discord;
using Orbit.Engine;

namespace Orbit.App.Services.Discord;

/// <summary>The one place an <see cref="EmbedContent"/> (pure, testable data) turns into an
/// actual Discord.Net wire type — kept separate from DiscordEmbedFormatter so that class stays
/// free of any Discord.Net dependency and is directly unit-testable.</summary>
internal static class DiscordEmbedConverter
{
    public static Embed ToDiscordEmbed(this EmbedContent content)
    {
        var builder = new EmbedBuilder()
            .WithTitle(content.Title)
            .WithColor(new Color((uint)content.Color))
            .WithAuthor("Orbit")
            .WithFooter("Orbit — CS2 Arbitrage Scanner")
            .WithTimestamp(content.Timestamp);

        if (content.Description is not null) builder.WithDescription(content.Description);
        if (content.ThumbnailUrl is not null) builder.WithThumbnailUrl(content.ThumbnailUrl);
        if (content.Url is not null) builder.WithUrl(content.Url);
        foreach (var field in content.Fields) builder.AddField(field.Name, field.Value, field.Inline);

        return builder.Build();
    }
}
