namespace Orbit.Core;

/// <summary>
/// Orbit's currency vocabulary: which display currencies exist, and what symbol each renders with.
///
/// This lives in Core, next to <see cref="FxRates"/> (which owns the conversion and formatting
/// rules), because it is the app's money vocabulary — not a property of any one output channel.
/// It previously lived on DiscordEmbedFormatter, which meant the FX service and the desktop
/// currency picker both had to reach into a Discord embed builder to format money; anyone
/// refactoring or removing Discord would have broken currency display app-wide.
/// </summary>
public static class Currency
{
    /// <summary>Every currency the Display Currency setting accepts, in the order a picker should
    /// present them — the single source of truth for that list app-wide.</summary>
    public static readonly string[] Supported = ["CZK", "USD", "EUR", "CHF", "BTC", "ETH", "SOL", "USDT"];

    /// <summary>
    /// Symbol for a currency code, shared by every surface that renders money (WPF view models,
    /// Discord webhook payloads, bot embeds, slash-command replies) so a price never renders as a
    /// bare, currency-ambiguous number. Multi-character codes carry a trailing space so
    /// "Kč 24.13"/"CHF 24.13" stay readable while "$24.13" stays tight.
    ///
    /// GBP is kept even though it isn't in <see cref="Supported"/> so a value saved before that
    /// list existed still formats correctly. An unknown code returns "" — callers that need a
    /// guaranteed unit (e.g. the suffix formatter) fall back to the raw code.
    /// </summary>
    public static string Symbol(string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => "$",
        "EUR" => "€",
        "GBP" => "£",
        "CZK" => "Kč ",
        "CHF" => "CHF ",
        "BTC" => "₿",
        "ETH" => "Ξ",
        "SOL" => "◎",
        "USDT" => "₮",
        _ => "",
    };
}
