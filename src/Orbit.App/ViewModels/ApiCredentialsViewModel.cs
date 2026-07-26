using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Orbit.Core;
using Orbit.Data;
using Orbit.Marketplaces;
using Orbit.Security;

namespace Orbit.App.ViewModels;

public partial class ApiCredentialsViewModel : ObservableObject
{
    [ObservableProperty] private bool _showInfoBanner = true;

    public ObservableCollection<MarketplaceCredentialRowViewModel> Rows { get; } = [];

    public ApiCredentialsViewModel(
        SecretVault vault,
        ActivityLogRepository activityLog,
        IPriceSource priceEmpire,
        IMarketplaceClient csFloat,
        WaxpeerClient waxpeer,
        SkinportClient skinport,
        CsMarketApiClient csMarketApi)
    {
        // CSFloat first: it's the only marketplace Orbit scans/buys from, so it's the one thing a
        // new user actually needs before anything works — the rest only improve pricing.
        Rows.Add(new MarketplaceCredentialRowViewModel(
            Marketplace.CSFloat, "CSFloat", "/Assets/MarketLogos/Badges/csfloat.png",
            CredentialKeys.CSFloatApiKey, vault, activityLog,
            (candidateKey, ct) => TestAccountAsync((IAccountTestable)csFloat, candidateKey, ct),
            isRequired: true,
            // Deliberately describes the path in words rather than deep-linking a page whose URL we
            // can't verify stays put; the link goes to CSFloat's official API documentation, which is
            // where the authentication section lives.
            setupHint: "Don't have one? Sign in at csfloat.com, open your account settings and generate "
                       + "an API key, then paste it here and press Test Connection.",
            setupUrl: "https://docs.csfloat.com"));

        Rows.Add(new MarketplaceCredentialRowViewModel(
            Marketplace.PriceEmpire, "PriceEmpire", "/Assets/MarketLogos/Badges/priceempire.png",
            CredentialKeys.PriceEmpireApiKey, vault, activityLog,
            async (candidateKey, ct) =>
            {
                var result = await priceEmpire.GetReferencePriceAsync(
                    "AK-47 | Redline", SkinWear.FieldTested, statTrak: false, credentialOverride: candidateKey, ct: ct);
                return result switch
                {
                    MarketplaceResult<MarketReference>.Success => (true, "Connected"),
                    MarketplaceResult<MarketReference>.LimitationResult l => (false, l.Limitation.Reason),
                    MarketplaceResult<MarketReference>.Error e => (false, e.Message),
                    _ => (false, "Unknown error"),
                };
            }));

        Rows.Add(new MarketplaceCredentialRowViewModel(
            Marketplace.Waxpeer, "Waxpeer", "/Assets/MarketLogos/Badges/waxpeer.png",
            CredentialKeys.WaxpeerApiKey, vault, activityLog,
            (candidateKey, ct) => TestAccountAsync(waxpeer, candidateKey, ct)));

        Rows.Add(new MarketplaceCredentialRowViewModel(
            Marketplace.Skinport, "SkinPort", "/Assets/MarketLogos/Badges/skinport.png",
            CredentialKeys.SkinportApiKey, vault, activityLog,
            (candidateKey, ct) => TestAccountAsync(skinport, candidateKey, ct),
            placeholderHint: "Client ID:Client Secret..."));

        Rows.Add(new MarketplaceCredentialRowViewModel(
            Marketplace.CsMarketApi, "CSMarketAPI", "/Assets/MarketLogos/Badges/csmarketapi.png",
            CredentialKeys.CsMarketApiKey, vault, activityLog,
            (candidateKey, ct) => TestAccountAsync(csMarketApi, candidateKey, ct)));
    }

    private static async Task<(bool Success, string Message)> TestAccountAsync(
        IAccountTestable client, string? candidateKey, CancellationToken ct)
    {
        var result = await client.GetAccountStatusAsync(candidateKey, ct);
        return result switch
        {
            MarketplaceResult<AccountStatus>.Success s => (
                s.Value.Connected,
                s.Value.Connected
                    ? $"Connected{(s.Value.BalanceAvailable is { } bal ? $" · balance {bal:0.00}" : "")}"
                    : "Not connected"),
            MarketplaceResult<AccountStatus>.LimitationResult l => (false, l.Limitation.Reason),
            MarketplaceResult<AccountStatus>.Error e => (false, e.Message),
            _ => (false, "Unknown error"),
        };
    }

    [RelayCommand]
    private void DismissInfoBanner() => ShowInfoBanner = false;
}
