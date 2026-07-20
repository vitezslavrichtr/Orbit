# Features

## Core Features

### Marketplace Monitoring
Orbit runs a continuous scan loop against supported marketplaces on a configurable interval,
pulling active listings and evaluating each one as it appears.

### Opportunity Detection
Every listing is checked against your active filters — price range, minimum profit, wear,
marketplace, and blacklist — and only genuine matches reach the feed or trigger a notification.

### Price Analysis
Listings are priced against independent reference data rather than trusted at face value. The
primary signal is CSFloat's own recent-sales history, float-matched to the specific listing
(an exact float match is preferred; the tolerance widens only as far as needed to find comparable
sales) over a rolling 30-day window — so the estimate reflects what similar items actually sold
for recently, not just a broad average. That's blended with the current median price across every
connected marketplace (PriceEmpire, Waxpeer, Skinport, CSMarketAPI — whichever have keys
configured), and falls back to CSFloat's own embedded reference price if nothing else is
reachable, so pricing keeps working without any paid subscriptions at all.

### Profit Estimation
Profit is calculated after marketplace and payout fees, not on the raw price spread — the number
you see in the feed is the number that matters.

### Real-Time Scanning
Scan interval, purchase limits per scan and per day, and display currency are all configurable
from Settings → Scan.

### Advanced Filters
Filter by price range, minimum profit percentage, item wear, and marketplace. Filters can be
saved as named presets and switched between instantly.

### Risk Controls
Every potential purchase — simulated or real — passes through the same safety gate:

- Minimum profit percentage
- Maximum purchase price
- Maximum daily spend
- Minimum liquidity and historical sales thresholds
- Duplicate-purchase protection
- A dashboard emergency stop that halts all purchasing immediately

Safety settings are re-evaluated at the moment a purchase is approved, not just when it's queued —
so tightening a limit takes effect immediately, even for matches already awaiting confirmation.

### Activity Logging
Every scan, price lookup, filter decision, and purchase attempt — including why something was
blocked — is recorded in the Activity Log for later review.

### Notification System
Desktop notifications, sound alerts, a Discord webhook, and a persistent Discord bot (DMs with
Approve/Reject buttons on pending purchases, `/status` `/pause` `/resume` `/emergencystop` slash
commands, daily summaries, and heartbeats) for opportunities, watchlist hits, pending approvals,
completed purchases, failed purchases, and marketplace/API errors. See
[Discord Notifications](discord-bot.md).

### Dashboard Analytics
The dashboard surfaces live scan status, session statistics (scans run, matches found, best
profit seen this session), pending approvals awaiting your decision, and recent purchase history
at a glance.

## Advanced Features

### Smart Filtering with Blacklist Autocomplete
Type a partial skin name into the blacklist and Orbit suggests matching items — including icons —
from its full skin catalog, so you don't need the exact name or wear string.

### Scan Presets
Save a filter configuration under a name and reload it later without re-entering every value.

### Session Statistics
Track scans run, opportunities found, and best profit percentage seen for the current session
directly on the dashboard.

### Trade Safety Controls
Two independent switches govern how purchases execute:

- **Simulation vs. Live** — Simulation never calls a real purchase endpoint. Switching to Live
  requires an explicit typed confirmation in-app.
- **Confirmation vs. Auto-Buy** — Confirmation mode surfaces every safety-approved match for you
  to approve or reject. Auto-Buy executes automatically once every guardrail passes.

### Settings Backup
Export your scan, safety, and filter configuration (including saved presets) to a JSON file, and
import it on another machine. API keys are never included in an export — they stay in the
encrypted local vault.

### Multi-Source Price Verification
Waxpeer, Skinport, and CSMarketAPI (alongside PriceEmpire) each feed directly into the current
cross-market median used for every profit calculation — not just credential verification —
whenever their API keys are configured.

## Planned / In Development

The following are not yet shipped. Track progress in the [Roadmap](roadmap.md).

- **Watchlists** — track specific items outside the active filter set
- **Historical price tracking** — trend charts beyond the current session
- **Expanded marketplace support** for scanning and purchasing beyond CSFloat
- **Advanced automation rules** beyond the current threshold-based safety gate
