# Security

Orbit handles marketplace API credentials that can move real money. This document covers how
credential security works, how to report a vulnerability, and recommendations for using Orbit
safely.

## Architecture summary

Orbit is a local desktop application with no backend server. There is no central point where
user data from multiple installations is aggregated — each installation only ever talks directly
to the marketplace and Discord endpoints you configure.

## API credential handling

- API keys are encrypted at rest using the **Windows Data Protection API (DPAPI)**, scoped to the
  Windows user account that stored them. A key encrypted under one Windows account cannot be
  decrypted by another account, even on the same machine.
- Encrypted keys are stored in `%LOCALAPPDATA%\Orbit\secrets.dat`. Nothing in that file is
  recoverable without the originating Windows user's credentials.
- Keys are never logged, never included in Activity Log entries, and never included in a settings
  export.
- Keys are transmitted only directly to the marketplace API that issued them, over HTTPS, exactly
  as required to authenticate a request. Orbit does not route credentials or requests through any
  intermediary server.

## Responsible disclosure

If you discover a security vulnerability in Orbit, please **do not open a public GitHub issue**.

Report it privately via [GitHub Security Advisories](../../security/advisories/new) (preferred),
or by emailing **security@orbit.example**.

Include:

- A description of the vulnerability and its potential impact
- Steps to reproduce
- Affected version

We aim to acknowledge reports within a few business days and will credit reporters (unless you
prefer to remain anonymous) once a fix ships.

> Replace the contact address above with your project's actual security contact before publishing.

## Security best practices for users

- Only download Orbit from the official [Releases](../../releases) page.
- Scope marketplace API keys as narrowly as the marketplace allows (e.g., disable withdrawal
  permissions if a key only needs to be used for pricing or listing data).
- Start in **Simulation mode** and review the Activity Log before enabling Live purchasing.
- Keep the emergency stop accessible — it immediately halts all purchasing.
- Back up your settings export periodically; it does not contain credentials, so it's safe to
  store outside the encrypted vault.
- If you suspect a marketplace API key has been compromised, revoke it from the marketplace's own
  dashboard immediately — Orbit cannot do this on your behalf.

## Scope

This policy covers the Orbit desktop application and its official repository. It does not cover
the security practices of third-party marketplaces or Discord itself — report issues with those
services directly to their respective teams.
