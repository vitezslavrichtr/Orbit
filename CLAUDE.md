# Orbit

CS2 marketplace scanner (WPF/.NET 8). See [docs/team-workflow.md](docs/team-workflow.md) for the
git/GitHub workflow this project uses — two people (Vítězslav + Ondra) work on this repo
asynchronously via GitHub, not via the synced Google Drive copy.

## Session workflow

- A `SessionStart` hook already runs `git pull --ff-only` automatically at the start of every
  session (`.claude/hooks/session-start-pull.sh`) — no need to be asked to do this.
- Near the end of a session, once meaningful changes have been made and are in a working state,
  proactively offer to commit and push them (don't push automatically/silently — offer it in
  chat and wait for a yes, per standard confirm-before-push behavior). Suggest a branch + PR
  instead of a direct push to `main` for anything beyond a small/low-risk change.
