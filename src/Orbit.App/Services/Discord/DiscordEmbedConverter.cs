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

        // No Inspect field/button here: Discord won't linkify a steam:// URL anywhere in an
        // embed (message text, masked markdown links, and Components Link buttons all either
        // show it as literal text or reject the send outright) — verified by trying all three.
        // The caller that has ComponentBuilder access (DiscordBotService) attaches an Inspect
        // button pointing at content.Url (the marketplace's own https page) instead, which
        // Discord will render, and which can hand off to steam:// from the browser itself.
        return builder.Build();
    }
}
