# Frequently Asked Questions

### What is Orbit?

Orbit is a Windows desktop application that monitors CS2 item marketplaces, verifies pricing
against independent reference data, and surfaces items listed below their estimated value —
after fees — so you can act on genuine opportunities instead of manually refreshing listings.

### How does Orbit work?

Orbit runs a scan loop on an interval you control. Each cycle, it pulls active listings from
supported marketplaces, prices them against reference data, applies your filters and safety
thresholds, and either logs a match, sends a notification, or (if Auto-Buy is enabled and every
guardrail passes) executes a purchase. Everything Orbit does is recorded in the Activity Log.

### Which marketplaces are supported?

- **CSFloat** — full scanning and purchasing support, plus its recent-sales history, which is the
  primary source Orbit prices listings against (float-matched to each specific listing).
- **PriceEmpire, Waxpeer, Skinport, and CSMarketAPI** — each feeds the current cross-market median
  price used in every profit calculation, whenever its API key is configured. None of these is
  required — pricing falls back to CSFloat's own embedded reference if none are reachable.
  Scanning and purchasing through marketplaces other than CSFloat is on the
  [roadmap](roadmap.md), not yet available.

### Do I need an account with Orbit itself?

No. Orbit has no account system, no login, and no backend server. You bring your own marketplace
API keys, which are encrypted and stored only on your machine.

### How do notifications work?

Orbit can send desktop notifications, play sound alerts, and — configured independently on the
Profile page — post to a Discord channel via a webhook and/or DM you directly through a bot you
create. See [Discord Notifications](discord-bot.md) for setup.

### Does Orbit require a Discord bot?

Only if you want direct-message alerts. The webhook channel doesn't need one — it's just a URL
you generate from your own Discord channel's settings, and Orbit is never invited anywhere for
it. Bot DMs are opt-in and require inviting a bot you create to a server you're also in (no
permissions beyond opening a DM).

### Is my API key safe?

API keys are encrypted at rest using Windows DPAPI, scoped to your Windows user account. They are
never transmitted anywhere except directly to the marketplace they authenticate — Orbit has no
server in between. See [Security](security.md) for details.

### Can Orbit lose me money?

Any automated trading tool carries risk. Orbit's default configuration is **Simulation +
Confirmation** — it will not spend real money unless you explicitly switch to Live mode, which
requires typing a confirmation phrase. Even in Live mode, every purchase passes through
configurable safety limits (minimum profit, maximum price, daily spend cap) re-evaluated at the
moment of purchase. Read the [Terms of Service](terms-of-service.md) trading risk disclaimer
before enabling Live mode.

### The scanner isn't finding any matches — why?

Common causes:

- No CSFloat API key configured — CSFloat requires authentication to browse listings.
- Filters are too narrow (price range, minimum profit %) for current market conditions.
- The scanner isn't started — check the dashboard status indicator.

Check Settings → Activity Log — Orbit logs the specific reason a scan cycle produced no results.

### Where is my data stored?

Locally, at `%LOCALAPPDATA%\Orbit\` — `orbit.db` (scan history, purchases, activity log,
non-secret settings), `secrets.dat` (encrypted API keys), and `crash.log` (written only if Orbit
hits an unexpected error — attach it if you report a bug). Deleting this folder resets Orbit to a
first-run state.

### Why is Orbit still running after I closed the window?

Closing the window minimizes Orbit to the system tray instead of quitting, so a running scan (and
any Live/Auto-Buy purchases) isn't interrupted by an accidental click. Right-click the tray icon
and choose **Exit** to actually stop it.

### How do I back up my configuration?

Settings → Scan → Export Settings saves your scan, safety, and filter configuration (including
presets) to a JSON file. API keys are intentionally excluded and must be re-entered on import for
security.

### I found a bug — where do I report it?

Open an issue using the bug report template in the repository's Issues tab. For security
vulnerabilities, see the responsible disclosure process in [Security](security.md) instead of
filing a public issue.
