namespace Orbit.Core;

/// <summary>Result of matching recent sales against a target float. See <see cref="SalesPriceEstimator"/>.</summary>
public sealed class SalesEstimate
{
    /// <summary>Weighted price estimate, or null when no comparable sale exists in the window.</summary>
    public required decimal? Price { get; init; }

    /// <summary>How many sales contributed to <see cref="Price"/>.</summary>
    public required int SampleSize { get; init; }

    /// <summary>
    /// The float tolerance (± this value) that had to be used to find comparable sales, or null
    /// when either no target float was given or no sale carried a float at all.
    /// </summary>
    public double? ToleranceUsed { get; init; }
}
