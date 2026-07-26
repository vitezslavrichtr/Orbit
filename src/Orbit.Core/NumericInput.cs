using System.Globalization;

namespace Orbit.Core;

/// <summary>
/// Strict parsing for user-typed money/count fields.
///
/// WHY THIS EXISTS: the obvious `decimal.TryParse(s, out v)` (and any parse using
/// <see cref="NumberStyles.Number"/>) allows group separators. Because Orbit forces
/// InvariantCulture app-wide, that makes "," a THOUSANDS separator — so a European user typing
/// "42,50" for a sale price silently records 4250, and typing "50,00" for a daily-spend cap
/// silently sets 5000. Both are 100x errors in the dangerous direction: one corrupts the money
/// ledger, the other raises a real-money safety cap far beyond what the user intended.
///
/// The rule here is deliberately conservative for a money app: NEVER guess. A separator we can't
/// interpret unambiguously is rejected with a message telling the user exactly what to type,
/// rather than silently accepting a number that means something else.
/// </summary>
public static class NumericInput
{
    // Dot decimal separator only; no AllowThousands, so "1,234" and "42,50" are both rejected
    // instead of being reinterpreted. Leading sign is allowed so a negative can be caught and
    // reported as "can't be negative" rather than the vaguer "must be a number".
    private const NumberStyles MoneyStyles =
        NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign;

    private const NumberStyles CountStyles =
        NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign;

    public const string CommaHint = "Use a dot for decimals (e.g. 42.50), not a comma.";

    /// <summary>A required non-negative amount. Blank is an error.</summary>
    public static bool TryParseAmount(string? input, out decimal value, out string error)
    {
        value = 0m;
        var text = input?.Trim() ?? "";
        if (text.Length == 0) { error = "Enter a number (e.g. 42.50)."; return false; }
        if (text.Contains(',')) { error = CommaHint; return false; }
        if (!decimal.TryParse(text, MoneyStyles, CultureInfo.InvariantCulture, out var parsed))
        {
            error = "Enter a number (e.g. 42.50).";
            return false;
        }
        if (parsed < 0m) { error = "Can't be negative."; return false; }
        value = parsed;
        error = "";
        return true;
    }

    /// <summary>An optional non-negative amount: blank means "no limit" and yields null.</summary>
    public static bool TryParseOptionalAmount(string? input, out decimal? value, out string error)
    {
        value = null;
        error = "";
        var text = input?.Trim() ?? "";
        if (text.Length == 0) return true; // blank = no limit
        if (!TryParseAmount(text, out var parsed, out error)) return false;
        value = parsed;
        return true;
    }

    /// <summary>
    /// A required non-negative whole number (counts, intervals, liquidity).
    ///
    /// <paramref name="minimum"/> raises the floor above zero for fields where 0 is syntactically
    /// valid but silently disables the feature — the purchase-per-scan/per-day caps are the case
    /// this exists for, since 0 there makes the scan loop skip every candidate forever while the
    /// save still reports success.
    /// </summary>
    public static bool TryParseCount(string? input, out int value, out string error, int minimum = 0)
    {
        value = 0;
        var text = input?.Trim() ?? "";
        if (text.Length == 0) { error = "Enter a whole number."; return false; }
        if (text.Contains(',') || text.Contains('.')) { error = "Enter a whole number (no decimals)."; return false; }
        if (!int.TryParse(text, CountStyles, CultureInfo.InvariantCulture, out var parsed))
        {
            error = "Enter a whole number.";
            return false;
        }
        if (parsed < 0) { error = "Can't be negative."; return false; }
        if (parsed < minimum) { error = $"Enter a whole number of at least {minimum}."; return false; }
        value = parsed;
        error = "";
        return true;
    }

    /// <summary>An optional non-negative whole number: blank means "no limit" and yields null.</summary>
    public static bool TryParseOptionalCount(string? input, out int? value, out string error)
    {
        value = null;
        error = "";
        var text = input?.Trim() ?? "";
        if (text.Length == 0) return true; // blank = no limit
        if (!TryParseCount(text, out var parsed, out error)) return false;
        value = parsed;
        return true;
    }

    /// <summary>An optional float in [0,1] — the wear/float filters. Blank yields null.</summary>
    public static bool TryParseOptionalFloatValue(string? input, out double? value, out string error)
    {
        value = null;
        error = "";
        var text = input?.Trim() ?? "";
        if (text.Length == 0) return true;
        if (text.Contains(',')) { error = CommaHint; return false; }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            error = "Enter a number between 0 and 1 (e.g. 0.15).";
            return false;
        }
        if (parsed is < 0 or > 1) { error = "Float must be between 0 and 1."; return false; }
        value = parsed;
        return true;
    }
}
