# Contributing to Orbit

Thanks for your interest in improving Orbit. This document covers how to set up a development
environment, the conventions the codebase follows, and how to submit changes.

## Before you start

- For anything beyond a small fix, please open an issue first to discuss the change. It saves
  everyone time if a design direction doesn't fit before code is written.
- Check open issues and pull requests to avoid duplicate work.

## Development setup

Requirements: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), Windows 10/11 (the
UI project targets `net8.0-windows` and depends on WPF).

```powershell
git clone https://github.com/<org>/orbit.git
cd orbit
dotnet build
dotnet run --project src/Orbit.App/Orbit.App.csproj
```

Run the test suite before submitting a change:

```powershell
dotnet test
```

## Project structure

```
src/
  Orbit.Core/          Domain models and pure calculation logic (fees, profit, filters, safety) — no I/O
  Orbit.Data/          SQLite persistence (EF Core): scans, price history, purchases, activity log, settings
  Orbit.Security/      DPAPI-backed credential vault
  Orbit.Marketplaces/  Marketplace API clients and rate limiting
  Orbit.Engine/        Background scan loop, safety guard, purchase execution
  Orbit.App/           WPF UI (MVVM via CommunityToolkit.Mvvm)
tests/
  Orbit.Tests/         xUnit tests for Orbit.Core, Orbit.Engine, and Orbit.Marketplaces
docs/                  Reference documentation
```

## Coding conventions

- **MVVM throughout the UI layer.** ViewModels use `CommunityToolkit.Mvvm` (`[ObservableProperty]`,
  `[RelayCommand]`); views stay declarative XAML with no code-behind logic beyond wiring.
- **Keep `Orbit.Core` free of I/O.** Fee, profit, and filter calculations must stay pure and
  independently testable.
- **Safety-relevant logic needs test coverage.** Anything touching purchase execution, spend
  limits, or the emergency stop must have a corresponding test in `Orbit.Tests`.
- **Match existing patterns.** Prefer the conventions already used in a file over introducing a
  new abstraction, dependency, or style.
- **No dead code.** Remove unused parameters, feature flags, and commented-out blocks rather than
  leaving them for later.

## Commit and PR guidelines

- Keep commits focused; avoid bundling unrelated changes.
- Write commit messages that explain *why* a change was made, not just what changed.
- Fill out the pull request template, including the test plan.
- A PR that touches purchase execution, safety limits, or credential handling should call that out
  explicitly in the description.

## Reporting bugs and requesting features

Use the issue templates under `.github/ISSUE_TEMPLATE/`. Include reproduction steps, expected vs.
actual behavior, and your Orbit version for bug reports.

## Security issues

Do not open a public issue for a security vulnerability. See [`docs/security.md`](docs/security.md)
for the responsible disclosure process.

## Code of Conduct

This project follows the [Code of Conduct](CODE_OF_CONDUCT.md). By participating, you're expected
to uphold it.
