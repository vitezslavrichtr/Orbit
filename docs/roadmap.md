# Roadmap

This roadmap reflects current direction, not a fixed schedule. Priorities shift based on user
feedback — see [Contributing](../CONTRIBUTING.md) if you'd like to help with something here.

## Version 1.x — Shipped

- [x] Real-time scanning with configurable interval and purchase limits
- [x] Independent price verification (PriceEmpire + CSFloat embedded reference fallback)
- [x] Fee-aware profit estimation
- [x] Configurable risk controls and emergency stop
- [x] Simulation and Live trading modes with Confirmation / Auto-Buy
- [x] Blacklist filtering with skin-name autocomplete
- [x] Scan filter presets
- [x] Session statistics and activity logging
- [x] Desktop notifications and sound alerts
- [x] Discord webhook notifications
- [x] Settings export / import

## Version 2.x — Planned

- [ ] **Historical price tracking** — trend charts beyond the current session, so you can see how
  an item's pricing moved over time
- [ ] **Watchlists** — track specific items outside your active filter set
- [ ] **Expanded marketplace support** — scanning and purchasing through Waxpeer, Skinport, and
  CSMarketAPI, beyond their current use for pricing and credential verification
- [ ] **Advanced automation rules** — conditional logic beyond the current threshold-based safety
  gate (e.g. per-item or per-category rules)
- [ ] **Realized P&L tracking** — profit/loss on completed round-trips (buy → resell), not just
  estimated profit at time of purchase

## Under consideration

- An onboarding wizard for first-run setup
- An interactive Discord bot (slash commands, daily summaries, scanner status on demand) as an
  extension of the current webhook-based notifications
- Cross-machine sync for settings and watchlists

## Feedback

Have a feature request or a different priority order in mind? Open an issue using the feature
request template.
