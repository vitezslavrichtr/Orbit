using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Orbit.Core;
using Orbit.Data;
using Orbit.Engine;

namespace Orbit.App.Services.Discord;

/// <summary>
/// Global slash commands (/status, /pause, /resume, /emergencystop) and the Approve/Reject
/// button handlers for pending-purchase DMs. Registered into Discord.Net's InteractionService by
/// DiscordBotService.StartAsync, constructed via the app's DI container so it can reach the same
/// singletons everything else does.
///
/// Slash commands are global, so anyone who shares a server with the bot (or DMs it directly)
/// could in principle try to invoke one — IsAuthorized rejects everyone except the single
/// configured DiscordUserId. Button clicks skip that check: they only ever arrive on a DM Orbit
/// itself sent, and a DM channel is only ever visible to the bot and that one recipient.
/// </summary>
public sealed class DiscordCommandModule(
    AppSettingsService settings, ScanEngine scanEngine, StatisticsService statisticsService,
    ActivityLogRepository activityLog, PurchaseExecutor purchaseExecutor, PurchaseRepository purchaseRepository,
    DiscordBotService bot)
    : InteractionModuleBase<SocketInteractionContext>
{
    private bool IsAuthorized => Context.User.Id.ToString() == settings.ScanSettings.DiscordUserId;

    [SlashCommand("status", "Show Orbit's current scanning status")]
    public async Task StatusAsync()
    {
        if (!IsAuthorized)
        {
            await RespondAsync("This bot is configured for a specific Orbit user only.", ephemeral: true);
            return;
        }

        var today = await statisticsService.BuildAsync(StatsPeriod.Today);
        var safety = settings.SafetySettings;
        var content = DiscordEmbedFormatter.ForStatus(
            scanEngine.IsRunning, safety.TradeMode, safety.PurchaseMode, safety.EmergencyStop,
            today.TotalScans, today.OpportunitiesFound, today.Purchases, today.AverageOpportunityProfitPercent);

        await RespondAsync(embed: content.ToDiscordEmbed(bot.ResolveLogoEmojiTag()), ephemeral: true);
        await activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Discord /status command used.");
    }

    [SlashCommand("pause", "Pause the Orbit scanner")]
    public async Task PauseAsync()
    {
        if (!IsAuthorized)
        {
            await RespondAsync("This bot is configured for a specific Orbit user only.", ephemeral: true);
            return;
        }

        await scanEngine.StopAsync("Discord");
        await RespondAsync("Scanner paused.", ephemeral: true);
        await activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Scanner paused via Discord /pause command.");
    }

    [SlashCommand("resume", "Resume the Orbit scanner")]
    public async Task ResumeAsync()
    {
        if (!IsAuthorized)
        {
            await RespondAsync("This bot is configured for a specific Orbit user only.", ephemeral: true);
            return;
        }

        await scanEngine.StartAsync("Discord");
        await RespondAsync("Scanner resumed.", ephemeral: true);
        await activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Scanner resumed via Discord /resume command.");
    }

    [SlashCommand("emergencystop", "Immediately halt all scanning and purchasing")]
    public async Task EmergencyStopAsync()
    {
        if (!IsAuthorized)
        {
            await RespondAsync("This bot is configured for a specific Orbit user only.", ephemeral: true);
            return;
        }

        await activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Emergency stop triggered via Discord /emergencystop command.");
        await settings.TriggerEmergencyStopAsync();
        await scanEngine.StopAsync("Discord-EmergencyStop");
        await RespondAsync("Emergency stop activated. Scanning and purchasing are halted.", ephemeral: true);
    }

    [ComponentInteraction("orbit_approve:*")]
    public Task ApproveButtonAsync(string purchaseIdRaw) => HandleApprovalButtonAsync(purchaseIdRaw, approve: true);

    [ComponentInteraction("orbit_reject:*")]
    public Task RejectButtonAsync(string purchaseIdRaw) => HandleApprovalButtonAsync(purchaseIdRaw, approve: false);

    private async Task HandleApprovalButtonAsync(string purchaseIdRaw, bool approve)
    {
        // Defer immediately: ConfirmPendingAsync can make a real HTTP purchase call, which can
        // easily exceed Discord's 3-second initial-response window. ModifyOriginalResponseAsync
        // below performs the actual edit once we know the outcome.
        await Context.Interaction.DeferAsync();

        if (!int.TryParse(purchaseIdRaw, out var purchaseId))
        {
            await Context.Interaction.ModifyOriginalResponseAsync(m => m.Content = "Invalid approval request.");
            return;
        }

        await activityLog.LogAsync(ActivityEventType.DiscordInteraction,
            $"Discord {(approve ? "Approve" : "Reject")} button clicked for purchase #{purchaseId}.");

        var current = await purchaseRepository.GetByIdAsync(purchaseId);
        if (current is null || current.Status != PurchaseStatus.PendingConfirmation)
        {
            await Context.Interaction.ModifyOriginalResponseAsync(m =>
            {
                m.Content = "This purchase was already handled — no action taken.";
                m.Components = new ComponentBuilder().Build();
            });
            return;
        }

        PurchaseEntity? result;
        if (approve)
        {
            result = await purchaseExecutor.ConfirmPendingAsync(purchaseId);
        }
        else
        {
            await purchaseExecutor.RejectPendingAsync(purchaseId);
            result = await purchaseRepository.GetByIdAsync(purchaseId);
        }

        var outcome = result?.Status switch
        {
            PurchaseStatus.Filled => "Purchase executed.",
            PurchaseStatus.SimulatedFilled => "Recorded as a simulated purchase.",
            PurchaseStatus.Rejected => "Purchase rejected.",
            PurchaseStatus.Failed => "Purchase failed — check the Activity Log.",
            PurchaseStatus.PendingConfirmation => "Approval blocked — check the Activity Log for the reason.",
            _ => "Done.",
        };

        await Context.Interaction.ModifyOriginalResponseAsync(m =>
        {
            m.Content = outcome;
            m.Components = new ComponentBuilder().Build();
        });
    }

    [ComponentInteraction("orbit_buynow:*")]
    public async Task BuyNowButtonAsync(string token)
    {
        // Deferred immediately: TryPurchaseCandidateAsync can make a real HTTP purchase call,
        // which can easily exceed Discord's 3-second initial-response window.
        await Context.Interaction.DeferAsync();

        if (!bot.TryTakePendingOpportunity(token, out var opportunity) || !MessageMatches(opportunity))
        {
            await Context.Interaction.ModifyOriginalResponseAsync(m =>
            {
                m.Content = "This opportunity has expired (or Orbit restarted since the alert was sent) — wait for a fresh one.";
                m.Components = new ComponentBuilder().Build();
            });
            return;
        }

        await activityLog.LogAsync(ActivityEventType.DiscordInteraction,
            $"Discord Buy Now clicked for {opportunity!.Listing.SkinName} at {opportunity.Listing.ListedPrice:0.00}.");

        var result = await scanEngine.TryPurchaseCandidateAsync(opportunity.Listing);
        var purchased = result.Entity?.Status is PurchaseStatus.Filled or PurchaseStatus.SimulatedFilled;

        var outcome = result.Entity?.Status switch
        {
            PurchaseStatus.Filled => "Purchase executed.",
            PurchaseStatus.SimulatedFilled => "Recorded as a simulated purchase.",
            PurchaseStatus.PendingConfirmation => "Sent for confirmation — check your DMs.",
            PurchaseStatus.Failed => "Purchase failed — check the Activity Log.",
            null => $"Not purchased: {result.BlockedReason}",
            _ => "Done.",
        };

        await Context.Interaction.ModifyOriginalResponseAsync(m =>
        {
            if (purchased)
            {
                m.Embed = RebuildEmbed(Context.Interaction, "✅ Purchased", DiscordEmbedFormatter.ColorGreen);
                var builder = new ComponentBuilder();
                if (!string.IsNullOrWhiteSpace(opportunity.Listing.InspectUrl))
                    builder.WithButton("Inspect", style: ButtonStyle.Link, url: opportunity.Listing.InspectUrl, emote: new Emoji("🔍"));
                m.Components = builder.Build();
            }
            else
            {
                m.Content = outcome;
                m.Components = new ComponentBuilder().Build();
            }
        });
    }

    [ComponentInteraction("orbit_dismiss:*")]
    public async Task DismissButtonAsync(string token)
    {
        await Context.Interaction.DeferAsync();

        if (bot.TryTakePendingOpportunity(token, out var opportunity) && MessageMatches(opportunity))
        {
            await activityLog.LogAsync(ActivityEventType.DiscordInteraction,
                $"Discord opportunity for {opportunity!.Listing.SkinName} dismissed.");
        }

        var dismissedEmbed = RebuildEmbed(Context.Interaction, "❌ Dismissed.", DiscordEmbedFormatter.ColorRed);
        await Context.Interaction.ModifyOriginalResponseAsync(m =>
        {
            m.Embed = dismissedEmbed;
            m.Components = new ComponentBuilder().Build();
        });
    }

    /// <summary>Turns the original embed into a differently-colored, no-longer-clickable card
    /// with a new title — same item/price/float fields, kept as a record of what happened, but
    /// the title no longer links out to the listing. Rebuilt field-by-field (rather than editing
    /// the original) since Discord.Net's IEmbed has no mutable builder conversion. Shared by the
    /// "Dismissed" (red) and "Purchased" (green) outcomes.</summary>
    private static Embed? RebuildEmbed(IDiscordInteraction interaction, string title, int color)
    {
        if (interaction is not SocketMessageComponent component || component.Message.Embeds.Count == 0)
            return null;

        var original = component.Message.Embeds.First();
        var builder = new EmbedBuilder()
            .WithTitle(title)
            .WithColor(new Color((uint)color))
            .WithTimestamp(original.Timestamp ?? DateTimeOffset.UtcNow);

        if (original.Description is not null) builder.WithDescription(original.Description);
        if (original.Author is { } author) builder.WithAuthor(author.Name, author.IconUrl, author.Url);
        if (original.Footer is { } footer) builder.WithFooter(footer.Text, footer.IconUrl);
        if (original.Thumbnail is { } thumbnail) builder.WithThumbnailUrl(thumbnail.Url);
        foreach (var field in original.Fields) builder.AddField(field.Name, field.Value, field.Inline);

        return builder.Build();
    }

    /// <summary>Belt-and-suspenders check alongside the GUID token itself: confirms the click
    /// actually came from the same Discord message the pending opportunity was sent on, before
    /// acting on it. With a GUID-keyed cache this should never actually mismatch — it exists
    /// purely so a real-money purchase path fails loudly on an inconsistency instead of silently
    /// trusting it.</summary>
    private bool MessageMatches(DiscordBotService.PendingOpportunity? opportunity) =>
        opportunity is not null
        && Context.Interaction is SocketMessageComponent component
        && component.Message.Id == opportunity.Message.Id;
}
