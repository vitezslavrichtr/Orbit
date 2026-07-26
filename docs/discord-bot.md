# Discord Notifications

Orbit can deliver real-time alerts to Discord: opportunities as they're found, watchlist hits,
pending purchase approvals (with interactive Approve/Reject buttons), completed and failed
purchases, marketplace/API errors, daily summaries, and periodic heartbeats. Two independent
delivery channels are available — use either one, or both:

- **Webhook to a channel** — outgoing messages posted to a channel via a webhook URL. Simple,
  one-way, no bot required.
- **Bot direct messages** — a persistent Discord bot that runs for as long as Orbit is running.
  It DMs you directly, lets you buy an opportunity or approve/reject a pending purchase with a
  button tap, and answers slash commands (`/status`, `/pause`, `/resume`, `/emergencystop`).

The bot maintains a live gateway connection while Orbit is open — it reconnects automatically if
Discord drops the connection, and any DM enqueued while briefly disconnected is delivered once the
connection is back rather than being lost. It shuts down cleanly when Orbit closes.

## Setup: webhook (channel alerts)

1. In Discord, open the channel you want alerts sent to → **Edit Channel → Integrations →
   Webhooks → New Webhook**.
2. Name it (e.g. "Orbit") and copy its **Webhook URL**.
3. In Orbit, open the **Profile** page.
4. Paste the URL into **Discord Webhook URL** and toggle **Enable Discord Notifications** on.
5. Click **Test Webhook** — you should see a test embed appear in the channel within a few
   seconds. The result of the test (success or the specific failure reason) is shown in the app.
6. Click **Save Changes**.

## Setup: bot direct messages, buttons & slash commands

Unlike the webhook, this requires a real Discord bot — the webhook API has no way to send a DM,
receive a button click, or respond to a slash command.

1. In the [Discord Developer Portal](https://discord.com/developers/applications), open your
   application (or create one) → **Bot** tab → **Add Bot** (if not already added).
2. Under **Token**, click **Reset Token** and copy it. Treat this like a password — anyone with
   it can act as the bot everywhere it's installed. No *privileged* Gateway Intents (Message
   Content, Server Members, Presence) need to be enabled — Orbit's bot only uses the standard
   Guilds and Direct Messages intents.
3. **Invite the bot to a server you're also in**, with both the **`bot`** and
   **`applications.commands`** OAuth2 scopes checked (the second is required for the slash
   commands below to register and appear). No specific bot *permissions* are needed — go to
   **OAuth2 → URL Generator**, check those two scopes, copy the generated URL, open it, and add
   the bot to any server you're a member of. Discord only allows a bot to DM users it shares a
   server with, and slash commands are available in any server the bot has joined.
4. Get your **Discord User ID**: in Discord, enable **User Settings → Advanced → Developer
   Mode**, then right-click your own name/avatar → **Copy User ID**.
5. In Orbit, open the **Profile** page → **Direct Message Alerts**.
6. Paste the bot token into **Bot Token**, your ID into **Your Discord User ID**, and toggle
   **Enable Direct Message Alerts** on.
7. Click **Test DM** — you should receive a direct message from the bot within a few seconds.
8. Click **Save Changes**. The bot token is encrypted in the same local vault as your marketplace
   API keys; it is never stored in plain text and never leaves your machine except to authenticate
   directly to Discord. Saving with **Enable Direct Message Alerts** on connects the bot
   immediately — no restart of Orbit required. A status pill next to "Direct Message Alerts" on
   the Profile page shows **Connected** / **Connecting…** / **Disconnected** at all times.

Both channels are enabled immediately after saving and can be toggled off independently at any
time. Slash commands are registered globally with Discord the first time the bot connects, which
can take up to an hour to propagate — if `/status` doesn't autocomplete in Discord right away,
give it a little time.

## Slash commands

Available in any server the bot has joined. Every command checks that the invoking Discord user
matches the **Discord User ID** saved on the Profile page and silently refuses anyone else —
this is a personal trading bot, not a public one.

| Command | Effect |
|---|---|
| `/status` | Replies (visible only to you) with whether the scanner is running, trade/purchase mode, emergency-stop state, and today's scans/matches/purchases |
| `/pause` | Stops the scan loop |
| `/resume` | Starts the scan loop |
| `/emergencystop` | Immediately halts scanning and purchasing — same effect as the in-app kill switch |
| `/help` | Replies (visible only to you) with every command and what each alert button does |

## Buy Now / Dismiss buttons

Every **Opportunity Found** and **Watchlist Hit** DM includes **🛒 Buy Now** and **❌ Dismiss**
buttons (plus **🔍 Inspect**, below) — useful when the automatic pipeline skipped a listing (a
daily cap already hit, a conservative safety margin, etc.) but you still want it:

- **Buy Now** runs the listing through the exact same safety pipeline the automatic scanner uses
  — blacklist, the daily purchase cap, a fresh duplicate-asset check, and every
  `SafetyGuard` rule (emergency stop, minimum profit, max price, max daily spend, liquidity) —
  re-checked fresh at click time, not trusted from when the alert was first sent. It is **not**
  headless buying: in Confirmation mode it still queues a normal Approve/Reject request; in
  Simulation it records a paper trade; only Live + AutoBuy buys immediately.
- **Dismiss** just closes out the alert with no purchase attempt.
- Each opportunity can only be actioned once — the button click atomically claims it, so a
  double-click (or a click after it already expired) never buys the same listing twice.
- If nothing is clicked within the configurable timeout (**Approval requests expire after N
  minutes**, default 15, set on the Profile page), the buttons deactivate on their own. Restarting
  Orbit also invalidates any not-yet-clicked Buy Now button from before the restart — clicking it
  reports the alert as expired rather than doing nothing silently.
- On a successful purchase, the alert itself turns into a green **✅ Purchased** card (buttons
  replaced with just **🔍 Inspect**) instead of the original blue opportunity — a quick visual
  record of what you bought. Clicking **Dismiss** does the same in red, as **❌ Dismissed.**, with
  the listing link removed.
- If Buy Now is blocked (a safety rule, a cap, etc.) or the purchase itself fails, the alert turns
  red — **❌ Not Purchased** — with a one-line explanation of why and a concrete tip on what to
  change (which Settings page, which value) to allow it, plus **🔄 Retry** and **❌ Dismiss**
  buttons in place of Buy Now/Dismiss.

## Approve/Reject buttons

When a purchase needs your confirmation (Live + Confirmation mode), the DM includes **✅ Approve**
and **❌ Reject** buttons directly on the message:

- Clicking either re-validates every safety rule at that moment — not just at the time the
  opportunity was found — so a purchase can still be blocked (emergency stop, price cap, daily
  spend cap) even after you approve it, with the reason shown in the reply and logged.
- A purchase can only be actioned once: a second click, or a click after it was already handled
  another way (e.g. from within Orbit itself), is a no-op that tells you it was already handled.
- If nothing is clicked within the configurable timeout (**Approval requests expire after N
  minutes**, default 15, set on the Profile page), the buttons deactivate on their own and the
  request is logged as expired.
- Every click — approve, reject, blocked, or expired — is written to the Activity Log.

## Daily summaries & heartbeats

Both optional, both off by default, both configured on the Profile page under **Automated
Messages**:

- **Daily summary** — a DM roughly once every 24 hours of bot uptime with that day's scan count,
  opportunities found, purchases, success rate, and best trade.
- **Heartbeat** — a short "Orbit is online" DM at a configurable interval (default 6 hours),
  showing uptime and scans/matches/purchases since the last heartbeat — a low-effort way to
  confirm the scanner hasn't silently died if you're away from the desktop app for a while.

## Per-event notification settings

The Profile page's **Notify me about** section lets you toggle each DM category independently —
approval needed, purchase completed, purchase failed, watchlist hits, and API errors — on top of
the master **Enable Direct Message Alerts** switch. The webhook channel is still governed by a
single **Enable Discord Notifications** switch.

## Embed contents

Every notification — on both channels — is a Discord embed branded as **Orbit** (upload a custom
server emoji named `Orbit` and its image replaces the plain "Orbit" text as a small author icon
automatically — no restart needed; Discord doesn't render custom emoji inside author text, so
this is the icon slot, not the title), including whichever of the following fields apply to the
event:

- The item's name as the embed's headline, and a title prefixed with a small emoji — the
  marketplace's own custom server emoji on Opportunity Found/Watchlist Hit (upload one named
  after the marketplace, e.g. `CSFloat`, to your server and it's picked up automatically; falls
  back to a generic emoji until you do), or a contextual one elsewhere (✅ completed, ⏳ pending,
  ❌ failed, 🚨 API error, and so on)
- Price/profit fields, float/pattern/stickers — each with a small leading emoji for quick scanning
- A thumbnail image and a direct link to the listing, when available
- An **Inspect** button, when available — links to the marketplace's own item page rather than
  the raw in-game link directly, since Discord won't render a `steam://` URL as clickable in any
  form; the marketplace's page can hand off to the game from your browser
- A footer showing Orbit's current version, and a timestamp

Embeds are color-coded: **Orbit blue** for a fresh opportunity or watchlist hit, **green** for a
completed purchase, **red** for a dismissed alert or a failure, **orange** for a pending approval.

To avoid flooding a channel or your DMs, opportunity and API-error alerts are rate-limited to at
most one notification per 60 seconds per category. Discord's own rate limits are respected on
both channels, with delivery retried if a message is throttled; DMs enqueued while the bot is
briefly disconnected are delivered once it reconnects rather than being dropped.

## Developer Portal listing copy

The following can be used to fill out your Discord Application's listing in the Developer Portal:

**Short Description**
> Real-time CS2 marketplace alerts and controls — opportunities, purchase approvals, and trade
> outcomes, delivered to your Discord channel or DMs.

**Long Description**
> Orbit Notifications delivers real-time trading alerts from the Orbit desktop application to
> Discord — as a channel webhook, a direct message, or both. Get notified the moment a profitable
> CS2 marketplace opportunity is found and buy it on the spot with a button tap, approve or reject
> a pending purchase right from Discord, check scanner status and pause/resume/emergency-stop it
> with slash commands, and get daily summaries and heartbeat check-ins. Every purchase — whether
> triggered automatically or from a Discord button — passes through the exact same safety checks
> configured in Orbit (spend caps, profit thresholds, emergency stop). This bot only ever messages
> the single Discord user configured in Orbit — it does not read server messages or access other
> members' data.

**About Me**
> Orbit is a desktop application for monitoring CS2 item marketplaces and surfacing trading
> opportunities. This application powers Orbit's Discord notification and control integration.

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
  yet; complete step 3 of the bot setup above.
- **Test DM fails with "the bot token is invalid"** — the token was reset or copied incorrectly;
  get a fresh one from the Bot tab and re-enter it.
- **Status pill stuck on "Connecting…"** — check your internet connection and that the token is
  correct; Discord.Net retries automatically, so this should resolve itself once the underlying
  issue is fixed.
- **Slash commands don't appear in Discord** — first-time global command registration can take
  up to an hour to propagate; also confirm the bot was invited with the `applications.commands`
  scope (step 3 above).
- **A slash command silently does nothing** — commands only respond to the Discord user whose ID
  matches **Your Discord User ID** on the Profile page; anyone else gets an ephemeral "not
  authorized" reply.
- **No messages arrive but the test succeeded** — check that the relevant toggle and per-event
  checkbox on the Profile page are still on, and that the event actually occurred (check the
  Activity Log).
- **Messages stopped after working previously** — a webhook may have been deleted, a channel
  removed, or a bot token reset elsewhere; regenerate and update it on the Profile page.
