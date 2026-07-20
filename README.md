<div align="center">

# Orbit

**Marketplace intelligence for CS2 traders.**

Orbit is a Windows desktop application that monitors CS2 item marketplaces, evaluates pricing
in real time, and surfaces profitable opportunities the moment they appear — with the safety
controls, analytics, and notifications a serious trading workflow needs.

[Features](docs/features.md) · [FAQ](docs/faq.md) · [Security](docs/security.md) · [Roadmap](docs/roadmap.md)

</div>

---

## Overview

Manually watching marketplace listings doesn't scale — prices move in seconds, and the best
opportunities are gone before a human notices them. Orbit runs a continuous scan loop against
supported marketplaces, prices every listing against independent reference data, and calculates
true profit after fees before anything reaches you.

Every match is filtered through configurable risk controls, logged for later review, and — if
you choose — delivered instantly to your desktop or a Discord channel. Nothing executes without
passing your safety thresholds, and live purchasing is opt-in and explicitly confirmed, never a
default.

Orbit is a native application, not a web dashboard or a hosted service. It runs entirely on your
machine, your API credentials never leave it, and there is no account or backend required to use
it.

## Key Features

- **Real-time scanning** of CS2 marketplace listings on a configurable interval
- **Independent price verification** against multiple reference sources, not just the listing price
- **Profit estimation** that accounts for marketplace and payout fees before a number ever reaches you
- **Configurable risk controls** — minimum profit, price ceilings, daily spend limits, liquidity
  thresholds, and an emergency stop
- **Simulation mode** to validate a strategy with zero financial risk before going live
- **Blacklist filtering** with instant skin-name autocomplete
- **Scan presets** to save and switch between filter configurations
- **Session and activity analytics**, with a full audit log of every decision Orbit made and why
- **Desktop and Discord notifications** for opportunities, pending approvals, completed and failed
  purchases, and marketplace errors
- **Local-first data**: encrypted credential storage, local SQLite history, no telemetry

See [`docs/features.md`](docs/features.md) for the complete feature reference.

## Screenshots

> _Screenshots of the dashboard, scanner, and settings views go here._

## Installation

Orbit doesn't have a tagged release yet — build it from source. It's still a single,
self-contained `.exe` once published: no installer, no separate .NET runtime to install, no
external dependencies at runtime.

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet build
dotnet run --project src/Orbit.App/Orbit.App.csproj
```

```powershell
# Run the test suite
dotnet test

# Publish a standalone executable (src/Orbit.App/bin/Release/net8.0-windows/win-x64/publish/Orbit.exe)
dotnet publish src/Orbit.App/Orbit.App.csproj -c Release -r win-x64
```

Orbit creates its data directory automatically at `%LOCALAPPDATA%\Orbit\` on first run. Windows
SmartScreen may warn about an unrecognized publisher the first time you run a freshly built,
unsigned exe — choose **More info → Run anyway**.

## Getting Started

1. **Add a marketplace API key.** Open **API Settings** and enter a key for at least one
   supported marketplace. Orbit currently scans and purchases through **CSFloat**; other
   integrations provide pricing and account verification (see [Features](docs/features.md)).
2. **Configure your filters.** Open **Settings → Filters** and set a price range, minimum profit
   percentage, and any wear or blacklist restrictions. Recommended starting values are pre-filled.
3. **Choose a mode.** Orbit defaults to **Simulation + Confirmation** — it will identify and log
   opportunities without spending anything. Review a few simulated matches before considering Live
   mode.
4. **Start the scanner.** Press **Start** on the dashboard. Matches appear in the live feed as
   they're found.
5. **(Optional) Connect Discord.** Open the **Profile** page to enable webhook and/or bot-DM
   notifications — see [Discord Notifications](docs/discord-bot.md) for setup instructions.

Closing the window (the ✕ button) doesn't quit Orbit — it minimizes to the system tray so
scanning keeps running in the background. Right-click the tray icon and choose **Exit** to
actually stop it.

## Pages

Beyond the scanning dashboard, the left-hand rail has:

| Page | Shows |
|---|---|
| **Portfolio** | Current inventory (with live valuation), realized & unrealized P&L, win rate, ROI, average hold time, capital deployed — and where you record an item as sold |
| **Statistics** | Today / week / month / lifetime totals: scans, opportunities, purchases, success rate, best trade, marketplace and skin breakdowns |

## Configuration

All configuration lives in the in-app **Settings** view:

| Tab | Controls |
|---|---|
| **Scan** | Scan interval, purchase limits per scan/day, display currency, desktop notification preferences, settings export/import |
| **Filters** | Price range, minimum profit %, wear, marketplace selection, blacklist, watchlist (favorite skins with price/float/profit alerts), saved presets |
| **Safety** | Simulation vs. Live, Confirmation vs. Auto-Buy, minimum profit %, max purchase price, max daily spend, liquidity thresholds, emergency stop |
| **API** | Per-marketplace credentials, connection testing, key management |
| **Profile** | Discord webhook and direct-message notification settings |

Settings (excluding API keys and the Discord webhook/bot token, which never leave the encrypted
local vault) can be exported to and imported from a JSON file for backup or transfer between
machines.

## Discord Notifications

Orbit can deliver alerts to Discord two ways, independently: an outgoing **webhook** to a channel
(no bot invitation or server permissions required), and/or a **persistent bot** you create that
runs for as long as Orbit is open — DMing you directly, letting you approve or reject pending
purchases with a button, and answering `/status`, `/pause`, `/resume`, and `/emergencystop` slash
commands. See [`docs/discord-bot.md`](docs/discord-bot.md) for the full setup guide, notification
reference, and Discord Developer Portal listing details.

## Security & Privacy

- API keys are encrypted at rest using Windows DPAPI, scoped to your Windows user account, and
  never transmitted anywhere except directly to the marketplace they authenticate.
- Orbit has no backend server and collects no telemetry or usage analytics.
- All trade history, logs, and settings are stored locally in `%LOCALAPPDATA%\Orbit\`.

Full details: [`docs/security.md`](docs/security.md) ·
[`docs/privacy-policy.md`](docs/privacy-policy.md) ·
[`docs/terms-of-service.md`](docs/terms-of-service.md)

## FAQ

Common questions about supported marketplaces, notifications, and troubleshooting are answered in
[`docs/faq.md`](docs/faq.md).

## Roadmap

Planned work, including historical price trend charts and expanded marketplace support, is
tracked in [`docs/roadmap.md`](docs/roadmap.md).

## Contributing

Contributions are welcome. Please read [`CONTRIBUTING.md`](CONTRIBUTING.md) for development setup,
coding conventions, and the pull request process, and [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md)
before participating.

## License

Orbit is licensed under the [MIT License](LICENSE).

## Disclaimer

Orbit is an independent tool and is not affiliated with, endorsed by, or sponsored by Valve
Corporation, Steam, or any marketplace it integrates with. Trading digital items carries
financial risk; see the [Terms of Service](docs/terms-of-service.md) for details.
