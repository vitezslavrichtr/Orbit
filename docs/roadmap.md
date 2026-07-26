# Roadmap

This roadmap reflects current direction, not a fixed schedule. Priorities shift based on user
feedback — see [Contributing](../CONTRIBUTING.md) if you'd like to help with something here.

## Version 1.x — Shipped

- [x] Real-time scanning with configurable interval and purchase limits
- [x] Price verification: CSFloat recent-sales (float-matched, primary) blended with the current
  cross-market median (PriceEmpire, Waxpeer, Skinport, CSMarketAPI), falling back to CSFloat's
  embedded reference
- [x] Fee-aware profit estimation
- [x] Configurable risk controls and emergency stop
- [x] Simulation and Live trading modes with Confirmation / Auto-Buy
- [x] Blacklist filtering with skin-name autocomplete
- [x] Scan filter presets
- [x] Session statistics and activity logging
- [x] Desktop notifications, sound alerts, and Discord notifications (webhook + bot DM)
- [x] Settings export / import
- [x] **Watchlists** — favorite skins with price/float/profit-% alert thresholds
- [x] **Realized P&L tracking** — a Portfolio page with recorded sales, realized/unrealized P&L,
  ROI, win rate, and average hold time
- [x] **Statistics page** — today/week/month/lifetime scan and trading breakdowns
- [x] **Interactive Discord bot** — a persistent, auto-reconnecting bot that approves/rejects
  pending purchases via message buttons, answers `/status` `/pause` `/resume` `/emergencystop`
  slash commands, and sends daily summaries and heartbeat check-ins

## Version 2.x — Planned

- [ ] **Historical price tracking** — trend charts beyond the current session, so you can see how
  an item's pricing moved over time
- [ ] **Expanded marketplace support** — scanning and purchasing through Waxpeer, Skinport, and
  CSMarketAPI, beyond their current use for pricing and credential verification
- [ ] **Advanced automation rules** — conditional logic beyond the current threshold-based safety
  gate (e.g. per-item or per-category rules)
- [ ] **Multi-user Discord support** — the bot's DM/approval flow is already designed around a
  recipient concept rather than a single hardcoded user; extending the Profile page to register
  more than one recipient is the remaining piece

## Under consideration

- A dedicated first-run onboarding wizard (today, a "Getting Started" card on the Dashboard covers
  the same ground more lightly: add an API key, review Safety settings, optionally connect Discord)
- Cross-machine sync for settings and watchlists

## Feedback

Have a feature request or a different priority order in mind? Open an issue using the feature
request template.
