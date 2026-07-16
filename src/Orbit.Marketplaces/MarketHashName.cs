using Orbit.Core;

namespace Orbit.Marketplaces;

/// <summary>Builds/parses Steam-style market_hash_name strings used by both PriceEmpire and CSFloat.</summary>
public static class MarketHashName
{
    private static readonly Dictionary<SkinWear, string> WearLabels = new()
    {
        [SkinWear.FactoryNew] = "Factory New",
        [SkinWear.MinimalWear] = "Minimal Wear",
        [SkinWear.FieldTested] = "Field-Tested",
        [SkinWear.WellWorn] = "Well-Worn",
        [SkinWear.BattleScarred] = "Battle-Scarred",
    };

    public static string Build(string skinName, SkinWear wear, bool statTrak, bool souvenir)
    {
        var prefix = statTrak ? "StatTrak™ " : souvenir ? "Souvenir " : "";
        var wearSuffix = wear == SkinWear.NoWear || !WearLabels.TryGetValue(wear, out var label)
            ? ""
            : $" ({label})";
        return $"{prefix}{skinName}{wearSuffix}";
    }

    public static SkinWear ParseWear(string marketHashName)
    {
        foreach (var (wear, label) in WearLabels)
        {
            if (marketHashName.Contains(label, StringComparison.OrdinalIgnoreCase)) return wear;
        }
        return SkinWear.NoWear;
    }
}
