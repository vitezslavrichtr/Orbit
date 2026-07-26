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

    /// <summary>
    /// Defence-in-depth for the button handlers. Orbit only ever sends these buttons on the private
    /// 1:1 DM to the configured user, so in normal use the clicker IS that user and this always
    /// passes. But the Approve / Buy Now / Retry paths spend real money, and the class's original
    /// design simply ASSUMED that delivery invariant rather than checking it — so a misconfiguration
    /// (or any future change that ever posts these buttons somewhere less private) could let another
    /// account trigger a purchase. Verifying the clicker's id closes that gap for a cost of nothing.
    /// Returns true (and rejects the interaction) when the clicker isn't the configured user.
    /// </summary>
    private async Task<bool> RejectUnauthorizedClickAsync()
    {
        if (IsAuthorized) return false;
        await RespondAsync("This action is for the configured Orbit user only.", ephemeral: true);
        return true;
    }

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

        var (authorName, authorIconUrl) = bot.ResolveLogoAuthor();
        await RespondAsync(embed: content.ToDiscordEmbed(authorName, authorIconUrl), ephemeral: true);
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

        await scanEngine.StopAsync(ScanTrigger.Discord);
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

        // Refuse to resume while emergency stop is active — mirrors the Dashboard's own guard.
        // Without this, StartAsync would flip the UI to "running" and the scan loop would then
        // immediately self-halt on the emergency-stop check, leaving a misleading "resumed" reply.
        if (settings.SafetySettings.EmergencyStop)
        {
            await RespondAsync("Emergency stop is active — clear it in Orbit's Safety settings before resuming.", ephemeral: true);
            return;
        }

        await scanEngine.StartAsync(ScanTrigger.Discord);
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
        await scanEngine.StopAsync(ScanTrigger.DiscordEmergencyStop);
        await RespondAsync("Emergency stop activated. Scanning and purchasing are halted.", ephemeral: true);
    }

    [SlashCommand("help", "Show what Orbit's Discord bot can do")]
    public async Task HelpAsync()
    {
        if (!IsAuthorized)
        {
            await RespondAsync("This bot is configured for a specific Orbit user only.", ephemeral: true);
            return;
        }

        var (authorName, authorIconUrl) = bot.ResolveLogoAuthor();
        await RespondAsync(embed: DiscordEmbedFormatter.ForHelp().ToDiscordEmbed(authorName, authorIconUrl), ephemeral: true);
        await activityLog.LogAsync(ActivityEventType.DiscordInteraction, "Discord /help command used.");
    }

    [ComponentInteraction("orbit_approve:*")]
    public Task ApproveButtonAsync(string purchaseIdRaw) => HandleApprovalButtonAsync(purchaseIdRaw, approve: true);

    [ComponentInteraction("orbit_reject:*")]
    public Task RejectButtonAsync(string purchaseIdRaw) => HandleApprovalButtonAsync(purchaseIdRaw, approve: false);

    private async Task HandleApprovalButtonAsync(string purchaseIdRaw, bool approve)
    {
        if (await RejectUnauthorizedClickAsync()) return;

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
        if (await RejectUnauthorizedClickAsync()) return;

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

        await AttemptPurchaseAndRespondAsync(opportunity);
    }

    [ComponentInteraction("orbit_retry:*")]
    public async Task RetryButtonAsync(string token)
    {
        if (await RejectUnauthorizedClickAsync()) return;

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
            $"Discord Retry clicked for {opportunity!.Listing.SkinName} at {opportunity.Listing.ListedPrice:0.00}.");

        await AttemptPurchaseAndRespondAsync(opportunity);
    }

    [ComponentInteraction("orbit_dismiss:*")]
    public async Task DismissButtonAsync(string token)
    {
        if (await RejectUnauthorizedClickAsync()) return;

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

    /// <summary>Shared by Buy Now and Retry: run the safety-checked purchase pipeline and turn
    /// the result into the right card — green "Purchased" with just an Inspect button, a plain
    /// "sent for confirmation" reply, or (for anything blocked or failed) a red "Not Purchased"
    /// card with a reason-specific tip and fresh Retry/Dismiss buttons.</summary>
    private async Task AttemptPurchaseAndRespondAsync(DiscordBotService.PendingOpportunity opportunity)
    {
        var result = await scanEngine.TryPurchaseCandidateAsync(opportunity.Listing);

        if (result.Entity?.Status is PurchaseStatus.Filled or PurchaseStatus.SimulatedFilled)
        {
            await Context.Interaction.ModifyOriginalResponseAsync(m =>
            {
                m.Embed = RebuildEmbed(Context.Interaction, "✅ Purchased", DiscordEmbedFormatter.ColorGreen);
                var builder = new ComponentBuilder();
                // Never the raw steam:// inspect link itself — Discord's Components API rejects
                // it outright. The redirect page hands off to it from the browser instead.
                if (opportunity.Listing.InspectUrl is { } inspectUrl)
                {
                    builder.WithButton("Inspect", style: ButtonStyle.Link, url: DiscordEmbedFormatter.BuildInspectRedirectUrl(inspectUrl), emote: new Emoji("🔍"));
                }
                m.Components = builder.Build();
            });
            return;
        }

        if (result.Entity?.Status == PurchaseStatus.PendingConfirmation)
        {
            await Context.Interaction.ModifyOriginalResponseAsync(m =>
            {
                m.Content = "Sent for confirmation — check your DMs.";
                m.Components = new ComponentBuilder().Build();
            });
            return;
        }

        // Blocked outright (no PurchaseEntity ever created), or created-but-failed at the
        // marketplace — either way, nothing was bought. Give the user an actionable explanation
        // instead of a bare status line, and a fresh Retry token since the one that got us here
        // was already consumed.
        var reason = result.BlockedReason
            ?? "The purchase attempt failed — the listing may have already sold, or Orbit couldn't reach the marketplace.";
        var retryToken = Context.Interaction is SocketMessageComponent component
            ? bot.RegisterPendingOpportunity(opportunity.Listing, component.Message)
            : null;

        await Context.Interaction.ModifyOriginalResponseAsync(m =>
        {
            m.Embed = RebuildEmbed(Context.Interaction, "❌ Not Purchased", DiscordEmbedFormatter.ColorRed, $"{reason}\n\n{BuildAdvice(reason)}");
            var builder = new ComponentBuilder();
            if (retryToken is not null)
                builder.WithButton("Retry", $"orbit_retry:{retryToken}", ButtonStyle.Primary, emote: new Emoji("🔄"));
            builder.WithButton("Dismiss", retryToken is not null ? $"orbit_dismiss:{retryToken}" : "orbit_dismiss:expired", ButtonStyle.Danger, emote: new Emoji("❌"));
            m.Components = builder.Build();
        });
    }

    /// <summary>Turns a known block/failure reason into a one-line, actionable tip — what
    /// setting to change (and where) or whether it's worth just retrying.</summary>
    private static string BuildAdvice(string reason) => reason switch
    {
        _ when reason.Contains("daily purchase limit", StringComparison.OrdinalIgnoreCase) =>
            "💡 Raise **Max Purchases Per Day** in Settings → Scan, or wait until tomorrow.",
        _ when reason.Contains("Emergency stop", StringComparison.OrdinalIgnoreCase) =>
            "💡 Turn off Emergency Stop in Settings → Safety, then hit Retry.",
        _ when reason.Contains("max purchase price", StringComparison.OrdinalIgnoreCase) =>
            "💡 Raise **Max Purchase Price** in Settings → Safety, or skip this one.",
        _ when reason.Contains("max daily spend", StringComparison.OrdinalIgnoreCase) =>
            "💡 Raise **Max Daily Spend** in Settings → Safety, or wait until tomorrow.",
        _ when reason.Contains("blacklisted", StringComparison.OrdinalIgnoreCase) =>
            "💡 Remove this item from your blacklist in Settings if you want to buy it.",
        _ when reason.Contains("already purchased or is pending", StringComparison.OrdinalIgnoreCase) =>
            "💡 This one's already handled elsewhere — nothing more to do here.",
        _ when reason.Contains("Liquidity", StringComparison.OrdinalIgnoreCase) || reason.Contains("Historical sales", StringComparison.OrdinalIgnoreCase) =>
            "💡 Not enough sales history for Orbit to trust this price yet. Lower **Min Liquidity**/**Min Historical Sales** in Settings → Safety if you want to allow it.",
        _ when reason.Contains("Profit", StringComparison.OrdinalIgnoreCase) && reason.Contains("below the minimum", StringComparison.OrdinalIgnoreCase) =>
            "💡 The margin dropped below your minimum. Lower **Min Profit %** in Settings → Safety if you still want it.",
        _ when reason.Contains("Could not refresh pricing", StringComparison.OrdinalIgnoreCase) =>
            "💡 This is usually temporary — hit Retry in a moment.",
        _ => "💡 Check the **Activity Log** for the exact reason, then hit Retry if you want to try again.",
    };

    /// <summary>Turns the original embed into a differently-colored, no-longer-clickable card
    /// with a new title — same item/price/float fields, kept as a record of what happened, but
    /// the title no longer links out to the listing. Rebuilt field-by-field (rather than editing
    /// the original) since Discord.Net's IEmbed has no mutable builder conversion. Shared by the
    /// "Dismissed" (red), "Purchased" (green), and "Not Purchased" (red) outcomes.</summary>
    private static Embed? RebuildEmbed(IDiscordInteraction interaction, string title, int color, string? descriptionOverride = null)
    {
        if (interaction is not SocketMessageComponent component || component.Message.Embeds.Count == 0)
            return null;

        var original = component.Message.Embeds.First();
        var builder = new EmbedBuilder()
            .WithTitle(title)
            .WithColor(new Color((uint)color))
            .WithTimestamp(original.Timestamp ?? DateTimeOffset.UtcNow);

        var description = descriptionOverride ?? original.Description;
        if (description is not null) builder.WithDescription(description);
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
