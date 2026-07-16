# Discord Notifications

Orbit can deliver real-time alerts to a Discord channel: opportunities as they're found, pending
purchase approvals, completed and failed purchases, and marketplace/API errors.

> **This is a webhook integration, not an interactive bot.** Orbit sends outbound messages to a
> Discord channel via a webhook URL you create — it does not join your server, does not use a bot
> account or OAuth authorization, and does not read messages, commands, or server data. If you're
> configuring a Discord Application in the Developer Portal for Orbit, the **Interactions
> Endpoint URL** and **Linked Roles Verification URL** fields do not apply — leave them blank.
> Those fields are only required for bots that respond to slash commands or verify server roles,
> which Orbit does not currently do (see [Roadmap](roadmap.md)).

## Setup

1. In Discord, open the channel you want alerts sent to → **Edit Channel → Integrations →
   Webhooks → New Webhook**.
2. Name it (e.g. "Orbit") and copy its **Webhook URL**.
3. In Orbit, open the **Profile** page.
4. Paste the URL into **Discord Webhook URL** and toggle **Enable Discord Notifications** on.
5. Click **Test Webhook** — you should see a test embed appear in the channel within a few
   seconds. The result of the test (success or the specific failure reason) is shown in the app.
6. Click **Save Changes**.

Notifications are enabled immediately — no restart required — and can be disabled at any time
from the same page.

## Notification types

| Event | Trigger |
|---|---|
| **Opportunity Found** | A listing matches your active filters during a scan |
| **Pending Purchase Approval** | A match cleared safety checks and is waiting for your approval (Confirmation mode) |
| **Purchase Completed** | A purchase — real or simulated — finished successfully |
| **Purchase Failed** | A purchase attempt was rejected or errored |
| **API Errors** | A marketplace API call failed or returned a limitation Orbit couldn't resolve |

To avoid flooding a channel, opportunity and API-error alerts are rate-limited to at most one
notification per 60 seconds per category — Discord's own webhook rate limits are also respected
automatically, with delivery retried once if a message is throttled.

## Embed contents

Each notification is a Discord embed branded as **Orbit**, including whichever of the following
fields apply to the event:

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

If you're registering a Discord Application for Orbit's branding (e.g. to control the name, icon,
and avatar shown on incoming webhook messages, or in preparation for a future interactive bot),
the following can be used to fill out the Developer Portal listing:

**Short Description**
> Real-time CS2 marketplace alerts — opportunities, purchase approvals, and trade outcomes,
> delivered straight to your Discord channel.

**Long Description**
> Orbit Notifications delivers real-time trading alerts from the Orbit desktop application to your
> Discord server. Get notified the moment a profitable CS2 marketplace opportunity is found, when
> a purchase needs your approval, and when a trade completes or fails — with item details, pricing,
> and profit estimates included in every alert. Notifications are delivered via an outgoing
> webhook; Orbit never requires server access or permissions.

**About Me**
> Orbit is a desktop application for monitoring CS2 item marketplaces and surfacing trading
> opportunities. This application powers Orbit's optional Discord notification integration.

**Tags** (max 5)
> CS2, Marketplace, Alerts, Notifications, Automation

**Privacy Policy URL / Terms of Service URL**

Point these fields at the published versions of [`docs/privacy-policy.md`](privacy-policy.md) and
[`docs/terms-of-service.md`](terms-of-service.md) (for example, via GitHub Pages or the raw file
URL) once the repository is public. Review both documents and replace the placeholder contact
addresses before submitting them.

## Troubleshooting

- **Test Webhook fails immediately** — confirm the URL was copied in full and starts with
  `https://discord.com/api/webhooks/...`.
- **No messages arrive but the test succeeded** — check that **Enable Discord Notifications** is
  still on and that the relevant event actually occurred (check the Activity Log).
- **Messages stopped after working previously** — the webhook may have been deleted or the channel
  removed; generate a new one and update it on the Profile page.
