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
    ActivityLogRepository activityLog, PurchaseExecutor purchaseExecutor, PurchaseRepository purchaseRepository)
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

        await RespondAsync(embed: content.ToDiscordEmbed(), ephemeral: true);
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
}
