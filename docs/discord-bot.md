# Discord Notifications

Orbit can deliver real-time alerts to Discord: opportunities as they're found, pending purchase
approvals, completed and failed purchases, and marketplace/API errors. Two independent delivery
channels are available — use either one, or both:

- **Webhook to a channel** — outgoing messages posted to a channel via a webhook URL.
- **Bot direct message** — a Discord bot messages you personally, so alerts land in your DMs
  instead of (or alongside) a channel.

> **Not an interactive bot.** Even with direct messages enabled, Orbit's Discord integration
> never listens for slash commands, never reads messages, and never maintains a persistent
> gateway connection — it only ever sends outbound messages via Discord's REST API. If you're
> configuring a Discord Application in the Developer Portal for Orbit, the **Interactions
> Endpoint URL** and **Linked Roles Verification URL** fields do not apply — leave them blank.
> Those are only required for bots that respond to slash commands or verify server roles, which
> Orbit does not do (see [Roadmap](roadmap.md) for a future interactive bot under consideration).

## Setup: webhook (channel alerts)

1. In Discord, open the channel you want alerts sent to → **Edit Channel → Integrations →
   Webhooks → New Webhook**.
2. Name it (e.g. "Orbit") and copy its **Webhook URL**.
3. In Orbit, open the **Profile** page.
4. Paste the URL into **Discord Webhook URL** and toggle **Enable Discord Notifications** on.
5. Click **Test Webhook** — you should see a test embed appear in the channel within a few
   seconds. The result of the test (success or the specific failure reason) is shown in the app.
6. Click **Save Changes**.

## Setup: bot direct messages

Unlike the webhook, this requires a real Discord bot — the webhook API has no way to send a DM,
only a channel message.

1. In the [Discord Developer Portal](https://discord.com/developers/applications), open your
   application (or create one) → **Bot** tab → **Add Bot** (if not already added).
2. Under **Token**, click **Reset Token** and copy it. Treat this like a password — anyone with
   it can act as the bot everywhere it's installed. No privileged **Gateway Intents** need to be
   enabled; Orbit never opens a gateway connection.
3. **Invite the bot to a server you're also in.** Discord only allows a bot to DM users it shares
   a server with. Go to **OAuth2 → URL Generator**, check the **`bot`** scope only (no
   permissions are required — Orbit only opens a DM channel, it never posts to the server itself),
   copy the generated URL, open it, and add the bot to any server you're a member of.
4. Get your **Discord User ID**: in Discord, enable **User Settings → Advanced → Developer
   Mode**, then right-click your own name/avatar → **Copy User ID**.
5. In Orbit, open the **Profile** page → **Direct Message Alerts**.
6. Paste the bot token into **Bot Token**, your ID into **Your Discord User ID**, and toggle
   **Enable Direct Message Alerts** on.
7. Click **Test DM** — you should receive a direct message from the bot within a few seconds.
8. Click **Save Changes**. The bot token is encrypted in the same local vault as your marketplace
   API keys; it is never stored in plain text and never leaves your machine except to authenticate
   directly to Discord.

Both channels are enabled immediately after saving — no restart required — and can be toggled off
independently at any time.

## Notification types

| Event | Trigger |
|---|---|
| **Opportunity Found** | A listing matches your active filters during a scan |
| **Pending Purchase Approval** | A match cleared safety checks and is waiting for your approval (Confirmation mode) |
| **Purchase Completed** | A purchase — real or simulated — finished successfully |
| **Purchase Failed** | A purchase attempt was rejected or errored |
| **API Errors** | A marketplace API call failed or returned a limitation Orbit couldn't resolve |

To avoid flooding a channel or your DMs, opportunity and API-error alerts are rate-limited to at
most one notification per 60 seconds per category. Discord's own rate limits are respected on
both channels independently, with delivery retried once if a message is throttled.

## Embed contents

Every notification — on both channels — is a Discord embed branded as **Orbit**, including
whichever of the following fields apply to the event:

- Item name
- Listed price
- Estimated value
- Profit percentage
- Float (when available)
- Marketplace
- Timestamp
- A direct link to the listing (when the marketplace supports it)

Embeds are color-coded: green for opportunities and completed purchases, orange for pending
approvals, red for failures and errors.

## Developer Portal listing copy

The following can be used to fill out your Discord Application's listing in the Developer Portal:

**Short Description**
> Real-time CS2 marketplace alerts — opportunities, purchase approvals, and trade outcomes,
> delivered to your Discord channel or DMs.

**Long Description**
> Orbit Notifications delivers real-time trading alerts from the Orbit desktop application to
> Discord — as a channel webhook, a direct message, or both. Get notified the moment a profitable
> CS2 marketplace opportunity is found, when a purchase needs your approval, and when a trade
> completes or fails — with item details, pricing, and profit estimates included in every alert.
> No slash commands, no message reading, no server data access.

**About Me**
> Orbit is a desktop application for monitoring CS2 item marketplaces and surfacing trading
> opportunities. This application powers Orbit's optional Discord notification integration.

**Tags** (max 5)
> CS2, Marketplace, Alerts, Notifications, Automation

**Privacy Policy URL / Terms of Service URL**

Point these fields at the published versions of [`docs/privacy-policy.md`](privacy-policy.md) and
[`docs/terms-of-service.md`](terms-of-service.md) (for example, via GitHub Pages or the raw file
URL). Review both documents and replace the placeholder contact addresses before submitting them.

## Troubleshooting

- **Test Webhook fails immediately** — confirm the URL was copied in full and starts with
  `https://discord.com/api/webhooks/...`.
- **Test DM fails with "the bot can't message this user"** — the bot isn't in a server with you
  yet; complete step 3 of the DM setup above.
- **Test DM fails with "the bot token is invalid"** — the token was reset or copied incorrectly;
  get a fresh one from the Bot tab and re-enter it.
- **No messages arrive but the test succeeded** — check that the relevant toggle
  (**Enable Discord Notifications** or **Enable Direct Message Alerts**) is still on and that the
  event actually occurred (check the Activity Log).
- **Messages stopped after working previously** — a webhook may have been deleted, a channel
  removed, or a bot token reset elsewhere; regenerate and update it on the Profile page.
