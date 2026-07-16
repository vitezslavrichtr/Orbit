# Privacy Policy

**Last updated: July 2026**

This Privacy Policy describes how Orbit ("the application", "we", "us") handles information when
you use the Orbit desktop application and its optional Discord notification integration
("Orbit Notifications").

Orbit is a local desktop application with no backend server. This policy is short because there
is very little to collect: almost everything Orbit does happens entirely on your own machine.

## What data is collected

**By Orbit itself: none.** Orbit does not operate any server, does not collect analytics or
telemetry, does not track usage, and has no mechanism to receive data from your installation. We
— the developers — never see your marketplace activity, credentials, or configuration.

Data that exists **only on your local machine**, under your control:

- **Marketplace API credentials**, encrypted at rest via Windows DPAPI (see
  [Security](security.md)).
- **Scan history, purchase records, and activity logs**, stored in a local SQLite database.
- **Application settings**, including filters, safety thresholds, and (if you configure it) a
  Discord webhook URL.

None of the above is transmitted to us, sold, or shared with any third party by Orbit.

## What data is not collected

Orbit does not collect, and has no capability to collect:

- Personal identifying information (name, address, payment details)
- Your Steam or marketplace account credentials (only the API keys you explicitly provide)
- Browsing history or activity outside the application
- Device identifiers, location data, or telemetry of any kind

## Notification handling (Discord)

If you enable Discord notifications, Orbit sends outbound messages directly from your machine to
a Discord webhook URL that **you** create and control, using Discord's own webhook API. This is a
one-way, outbound-only integration:

- Orbit does not use a Discord bot account, does not request any OAuth scopes, and does not read
  messages, server data, or user data from Discord.
- The only data included in a notification is what's described in
  [Discord Notifications](discord-bot.md): item name, price, estimated value, profit percentage,
  float (when available), marketplace, and timestamp — data about a marketplace listing, not
  about you.
- Discord's own [Privacy Policy](https://discord.com/privacy) governs how Discord handles data
  once a message reaches their servers.

## API integrations

Orbit communicates directly with the marketplace APIs you configure (currently CSFloat,
PriceEmpire, Waxpeer, Skinport, and CSMarketAPI) using the credentials you provide. Each request
is made directly from your machine to that marketplace's API — Orbit does not proxy, log, or
retain the content of these requests beyond what's needed to display results in the application
and record them in your local activity log. Each marketplace's own privacy policy governs their
handling of the requests Orbit makes on your behalf.

## Security practices

See [Security](security.md) for detail on credential encryption, storage, and responsible
disclosure.

## Data retention

All data is retained locally, under your control, indefinitely, with one exception: scan
snapshots and activity log entries older than 30 days are automatically pruned to keep the local
database from growing unbounded. Purchase history is not pruned.

You can delete all Orbit data at any time by closing the application and deleting
`%LOCALAPPDATA%\Orbit\`.

## Your rights

Because Orbit stores data only on your own device, you have complete control over it at all
times:

- **Access** — all data is visible within the application or by inspecting the local database.
- **Export** — Settings → Scan → Export Settings produces a portable JSON file of your
  non-secret configuration.
- **Deletion** — delete `%LOCALAPPDATA%\Orbit\` to remove all locally stored data.

There is no account to close and no server-side copy of your data to request deletion of, because
none exists.

## Changes to this policy

If this policy changes, the "Last updated" date above will be revised and the change will be
noted in the repository's release notes.

## Contact

Questions about this policy: **privacy@orbit.example**.

> Replace the contact address above with your project's actual contact before publishing this
> policy, including submitting it to the Discord Developer Portal.
