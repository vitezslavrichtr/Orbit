# inspect-redirect

A tiny static page, deployed at https://inspect-redirect.vercel.app, that exists for one reason:
Discord will not render a `steam://` URL as clickable anywhere — not as a Components Link button
(rejects the send outright), not as a masked markdown link, and not even as bare unmasked text.
This page is the workaround: Orbit's Discord embeds link their Inspect button here instead of
directly to the `steam://` URL, e.g.:

```
https://inspect-redirect.vercel.app/?u=<url-encoded steam:// link>
```

Since it's an `https://` URL, Discord renders it as a normal clickable button. Once the user's
browser opens the page, client-side JS validates that `u` is genuinely a `steam://rungame/730/...`
CS2 inspect link (never anything else — this is deliberate, so the page can't be abused as an
open redirector for arbitrary URLs) and hands off to it via `window.location.href`. Browsers
typically show a one-time "Open Steam?" confirmation before following a custom-protocol redirect
— that's the browser's own security gate, not something this page can skip.

Built in `src/Orbit.Engine/DiscordEmbedFormatter.cs` via `BuildInspectRedirectUrl(steamUrl)`.

## Redeploying

No build step — it's a single static `index.html`. From this directory:

```bash
vercel deploy . -y
```

The stable URL (`https://inspect-redirect.vercel.app`) doesn't change across redeploys; only use
`--prod` if a preview alias needs promoting (the first deploy to a fresh Vercel project becomes
production automatically since there's nothing else to be production yet).
