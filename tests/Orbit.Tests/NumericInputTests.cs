using Orbit.Core;

namespace Orbit.Tests;

/// <summary>
/// Regression cover for the money-input parsing bug: every numeric settings/sale field used a parse
/// that allowed group separators, and because the app forces InvariantCulture that made "," a
/// THOUSANDS separator. A European user typing "42,50" recorded a 4250 sale (corrupting the ledger
/// and every realized-P&L figure), and "50,00" in Max Daily Spend silently saved a 5000 cap — 100x,
/// in the dangerous direction, on the control that limits real spending.
/// </summary>
public sealed class NumericInputTests
{
    [Theory]
    [InlineData("42,50")]   // decimal comma — used to parse as 4250
    [InlineData("1,234")]   // thousands separator — used to parse as 1234
    [InlineData("50,00")]   // the Max Daily Spend case
    [InlineData("1,000,000")]
    public void TryParseAmount_AnyCommaSeparator_IsRejectedNotReinterpreted(string input)
    {
        var ok = NumericInput.TryParseAmount(input, out var value, out var error);

        Assert.False(ok);
        Assert.Equal(0m, value);
        Assert.Equal(NumericInput.CommaHint, error);
    }

    [Theory]
    [InlineData("42.50", 42.50)]
    [InlineData("0", 0)]
    [InlineData("  10.25  ", 10.25)]
    [InlineData("1000000", 1000000)]
    public void TryParseAmount_DotDecimal_Parses(string input, double expected)
    {
        Assert.True(NumericInput.TryParseAmount(input, out var value, out var error));
        Assert.Equal((decimal)expected, value);
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12abc")]
    public void TryParseAmount_BlankOrGarbage_IsRejected(string input)
    {
        Assert.False(NumericInput.TryParseAmount(input, out _, out var error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void TryParseAmount_Negative_ReportsThatSpecifically()
    {
        Assert.False(NumericInput.TryParseAmount("-5", out _, out var error));
        Assert.Equal("Can't be negative.", error);
    }

    [Fact]
    public void TryParseOptionalAmount_Blank_MeansNoLimitNotZero()
    {
        // Load-bearing distinction: null = "no cap", 0 = "cap of zero". Conflating them either
        // deletes a spend limit or blocks every purchase.
        Assert.True(NumericInput.TryParseOptionalAmount("", out var value, out _));
        Assert.Null(value);

        Assert.True(NumericInput.TryParseOptionalAmount("0", out var zero, out _));
        Assert.Equal(0m, zero);
    }

    [Fact]
    public void TryParseOptionalAmount_CommaValue_IsRejectedSoACapIsNeverSilentlyDropped()
    {
        // The dangerous old behavior: unparseable -> null -> "no cap" while reporting "Saved."
        Assert.False(NumericInput.TryParseOptionalAmount("50,00", out var value, out var error));
        Assert.Null(value);
        Assert.Equal(NumericInput.CommaHint, error);
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData("  12 ", 12)]
    [InlineData("0", 0)]
    public void TryParseCount_WholeNumbers_Parse(string input, int expected)
    {
        Assert.True(NumericInput.TryParseCount(input, out var value, out _));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("1,000")]  // grouped
    [InlineData("2.5")]    // not a whole number
    [InlineData("abc")]
    [InlineData("")]
    public void TryParseCount_NonWholeOrGrouped_IsRejected(string input)
    {
        Assert.False(NumericInput.TryParseCount(input, out _, out var error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void TryParseCount_ZeroUnderAMinimumOfOne_IsRejected()
    {
        // The purchase-per-scan / per-day caps: 0 parses fine but makes the scan loop skip every
        // candidate forever, so the save has to reject it rather than report success.
        Assert.False(NumericInput.TryParseCount("0", out _, out var error, minimum: 1));
        Assert.NotEqual("", error);
        Assert.Contains("at least 1", error);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("50", 50)]
    public void TryParseCount_AtOrAboveTheMinimum_Parses(string input, int expected)
    {
        Assert.True(NumericInput.TryParseCount(input, out var value, out _, minimum: 1));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void TryParseCount_MinimumDefaultsToZero_SoExistingCallersAreUnaffected()
    {
        // Scan interval, liquidity and historical-sales counts all legitimately accept 0.
        Assert.True(NumericInput.TryParseCount("0", out var value, out _));
        Assert.Equal(0, value);
    }

    [Fact]
    public void TryParseCount_NegativeUnderAMinimum_StillReportsTheNegativeReason()
    {
        // "Can't be negative" is more useful than "at least 1" for a typed minus sign, so the
        // negative check has to stay ahead of the minimum check.
        Assert.False(NumericInput.TryParseCount("-3", out _, out var error, minimum: 1));
        Assert.Equal("Can't be negative.", error);
    }

    [Fact]
    public void TryParseOptionalCount_Blank_MeansNoLimit()
    {
        Assert.True(NumericInput.TryParseOptionalCount("", out var value, out _));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("0.15", 0.15)]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    public void TryParseOptionalFloatValue_InRange_Parses(string input, double expected)
    {
        Assert.True(NumericInput.TryParseOptionalFloatValue(input, out var value, out _));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("0,15")]   // decimal comma
    [InlineData("1.5")]    // out of [0,1]
    [InlineData("-0.1")]
    public void TryParseOptionalFloatValue_CommaOrOutOfRange_IsRejected(string input)
    {
        Assert.False(NumericInput.TryParseOptionalFloatValue(input, out _, out var error));
        Assert.NotEqual("", error);
    }
}
