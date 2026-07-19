#!/usr/bin/env bash
# SessionStart hook: pull the latest code from GitHub so whoever opens Claude Code in this
# repo (Vitezslav or Ondra) always starts from the current state without asking for it.
# See docs/team-workflow.md. Uses --ff-only on purpose: if a fast-forward isn't possible
# (e.g. local commits diverged from origin), this reports it instead of silently creating
# a merge commit nobody asked for.

if ! git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
  printf '{"systemMessage": "Not inside a git repository - skipped git pull."}'
  exit 0
fi

output=$(git pull --ff-only 2>&1)
status=$?
summary=$(printf '%s' "$output" | tail -3 | tr '\n' ' ')

if [ "$status" -eq 0 ]; then
  message="git pull: $summary"
else
  message="git pull failed (resolve manually - see docs/team-workflow.md): $summary"
fi

# Strip double quotes/backslashes so the message is always safe to embed in a JSON string
# (git output essentially never needs them to be readable, and this avoids sed replacement-
# escaping edge cases entirely).
safe=$(printf '%s' "$message" | sed 's/["\\]//g')
printf '{"systemMessage": "%s"}' "$safe"
