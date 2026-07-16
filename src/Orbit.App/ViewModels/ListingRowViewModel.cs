using System.Globalization;
using Orbit.Core;

namespace Orbit.App.ViewModels;

/// <summary>Display-ready projection of a scanned+priced listing for the live feed row.</summary>
public sealed class ListingRowViewModel(Listing listing, ProfitBreakdown profit)
{
    public Listing Listing { get; } = listing;
    public ProfitBreakdown Profit { get; } = profit;

    public string MarketplaceName => Listing.Marketplace.ToString();
    public string SkinName => Listing.SkinName.ToUpperInvariant();
    public string WearLabel => Listing.Wear switch
    {
        SkinWear.FactoryNew => "FN",
        SkinWear.MinimalWear => "MW",
        SkinWear.FieldTested => "FT",
        SkinWear.WellWorn => "WW",
        SkinWear.BattleScarred => "BS",
        _ => "",
    };
    public string StatTrakLabel => Listing.StatTrak ? "ST" : Listing.Souvenir ? "SV" : "";
    public string PriceLabel => Listing.ListedPrice.ToString("0.00");
    public string ProfitPercentLabel => $"{(Profit.ProfitPercent >= 0 ? "+" : "")}{Profit.ProfitPercent:0.#}%";
    public bool IsProfitable => Profit.ProfitPercent >= 0;
    // Explicit InvariantCulture (not the machine's locale) so month names and AM/PM stay in
    // English, matching the rest of the app, regardless of the user's Windows display language.
    public string ScanTimeLabel => Listing.SeenAt.ToLocalTime().ToString("MMM d, hh:mm tt", CultureInfo.InvariantCulture).ToUpperInvariant();

    /// <summary>Direct link to this listing on the marketplace's own site, for click-through.</summary>
    public string ListingUrl => Listing.Marketplace switch
    {
        Marketplace.CSFloat => $"https://csfloat.com/item/{Uri.EscapeDataString(Listing.Id)}",
        _ => "",
    };
}
