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

- **CSFloat** — full scanning and purchasing support.
- **PriceEmpire** — reference pricing (requires a paid API key; Orbit falls back to CSFloat's
  embedded reference pricing when it isn't configured).
- **Waxpeer, Skinport, and CSMarketAPI** — credential verification and secondary price lookups.
  Scanning and purchasing through these marketplaces is on the [roadmap](roadmap.md), not yet
  available.

### Do I need an account with Orbit itself?

No. Orbit has no account system, no login, and no backend server. You bring your own marketplace
API keys, which are encrypted and stored only on your machine.

### How do notifications work?

Orbit can send desktop notifications, play sound alerts, and post to a Discord channel via a
webhook you configure on the Profile page. See [Discord Notifications](discord-bot.md) for setup.

### Does Orbit require a Discord bot?

No. Discord notifications use an outgoing webhook — a URL you generate from your own Discord
channel's settings. Orbit never needs to be invited to your server, and it never requests any
Discord permissions or OAuth authorization.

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
non-secret settings) and `secrets.dat` (encrypted API keys). Deleting this folder resets Orbit to
a first-run state.

### How do I back up my configuration?

Settings → Scan → Export Settings saves your scan, safety, and filter configuration (including
presets) to a JSON file. API keys are intentionally excluded and must be re-entered on import for
security.

### I found a bug — where do I report it?

Open an issue using the bug report template in the repository's Issues tab. For security
vulnerabilities, see the responsible disclosure process in [Security](security.md) instead of
filing a public issue.
