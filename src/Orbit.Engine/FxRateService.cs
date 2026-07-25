using System.Text.Json;
using Orbit.Core;
using Orbit.Data;
using Orbit.Marketplaces;

namespace Orbit.Engine;

/// <summary>
/// The single place display money is converted and formatted. All stored amounts are USD (every
/// marketplace quotes USD); this turns a USD amount into the user's chosen display currency at the
/// moment it is rendered.
///
/// Behaviour that matters:
///  - Rates are cached in the settings store, so a restart (or a start with no internet) still
///    converts using the last known rates instead of silently mislabelling USD.
///  - If the chosen currency has NO rate at all, <see cref="Money"/> renders in USD with the USD
///    symbol. Showing an honest "$" beats showing "€" over a dollar figure.
///  - <see cref="IsStale"/> lets the UI disclose "rates from earlier" rather than implying the
///    conversion is live.
/// </summary>
public sealed class FxRateService(
    FxRateClient client,
    SettingsRepository settingsRepository,
    AppSettingsService settingsService,
    ActivityLogRepository activityLog)
{
    private const string RatesKey = "fx_rates";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private volatile FxRates _rates = FxRates.None;
    private DateTimeOffset _lastAttemptUtc = DateTimeOffset.MinValue;

    /// <summary>Raised when rates change, so views can re-render their money labels.</summary>
    public event EventHandler? RatesChanged;

    public FxRates Rates => _rates;

    public string DisplayCurrency => settingsService.ScanSettings.DisplayCurrency is { Length: > 0 } c ? c : "USD";

    /// <summary>True when the user picked a non-USD currency we currently have no rate for, so
    /// amounts are being shown in USD instead.</summary>
    public bool IsFallingBackToUsd =>
        !FxRates.IsUsd(DisplayCurrency) && !_rates.TryConvertFromUsd(1m, DisplayCurrency, out _);

    public bool IsStale => !FxRates.IsUsd(DisplayCurrency) && _rates.HasAny && _rates.IsStale(DateTimeOffset.UtcNow);

    /// <summary>The symbol actually being rendered — USD's when falling back.</summary>
    public string DisplaySymbol =>
        DiscordEmbedFormatter.CurrencySymbol(IsFallingBackToUsd ? "USD" : DisplayCurrency);

    /// <summary>
    /// Converts a USD amount to the display currency and formats it with the right symbol and
    /// precision (crypto needs more decimals than fiat). Falls back to USD when no rate exists.
    /// </summary>
    public string Money(decimal usdAmount, bool signed = false)
    {
        var currency = DisplayCurrency;
        if (_rates.TryConvertFromUsd(usdAmount, currency, out var converted))
        {
            return FxRates.Format(converted, currency, DiscordEmbedFormatter.CurrencySymbol(currency), signed);
        }
        return FxRates.Format(usdAmount, "USD", DiscordEmbedFormatter.CurrencySymbol("USD"), signed);
    }

    /// <summary>Suffix form ("24.13€") for the Dashboard tiles. Same conversion + USD fallback as
    /// <see cref="Money"/>.</summary>
    public string MoneySuffix(decimal usdAmount, bool signed = false)
    {
        var currency = DisplayCurrency;
        if (_rates.TryConvertFromUsd(usdAmount, currency, out var converted))
        {
            return FxRates.FormatSuffix(converted, currency, DiscordEmbedFormatter.CurrencySymbol(currency), signed);
        }
        return FxRates.FormatSuffix(usdAmount, "USD", DiscordEmbedFormatter.CurrencySymbol("USD"), signed);
    }

    /// <summary>
    /// Converts an amount the user TYPED (in whatever currency is displayed) back into USD for
    /// storage. When falling back to USD display the input is already USD, so this is a no-op —
    /// which is exactly right, since the field the user saw was labelled with the USD symbol.
    /// </summary>
    public decimal ToUsd(decimal displayAmount)
    {
        _rates.TryConvertToUsd(displayAmount, DisplayCurrency, out var usd);
        return usd;
    }

    /// <summary>Formats a USD amount for prefilling an input box: converted to the display
    /// currency, with the right precision, and NO symbol (the user shouldn't have to delete it).</summary>
    public string ToEditableString(decimal usdAmount)
    {
        var currency = DisplayCurrency;
        if (!_rates.TryConvertFromUsd(usdAmount, currency, out var converted))
        {
            converted = usdAmount;
            currency = "USD";
        }
        var pattern = "0." + new string('0', FxRates.DecimalsFor(currency));
        return converted.ToString(pattern, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Loads persisted rates, then refreshes if they're old. Safe to call on startup —
    /// never throws, and never blocks on the network longer than the HTTP timeout.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await LoadPersistedAsync(ct).ConfigureAwait(false);
        if (_rates.HasAny && !_rates.IsStale(DateTimeOffset.UtcNow)) return;
        await RefreshAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Refreshes from the network at most once per <see cref="RefreshInterval"/>.
    /// Pass force to bypass that (used when the user picks a new currency).</summary>
    public async Task RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        if (!force && DateTimeOffset.UtcNow - _lastAttemptUtc < RefreshInterval) return;

        if (!await _refreshGate.WaitAsync(0, ct).ConfigureAwait(false)) return; // a refresh is already running
        try
        {
            _lastAttemptUtc = DateTimeOffset.UtcNow;
            var fetched = await client.GetRatesAsync(ct).ConfigureAwait(false);
            if (fetched is null || !fetched.HasAny)
            {
                // Keep whatever we had; the UI discloses staleness rather than lying.
                if (!_rates.HasAny && !FxRates.IsUsd(DisplayCurrency))
                {
                    await SafeLogAsync("Could not fetch exchange rates — showing amounts in USD for now.", ct)
                        .ConfigureAwait(false);
                }
                return;
            }

            _rates = fetched;
            await PersistAsync(fetched, ct).ConfigureAwait(false);
            RatesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            await SafeLogAsync($"Exchange-rate refresh failed: {ex.Message}", ct).ConfigureAwait(false);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public Task RefreshAsync(CancellationToken ct) => RefreshAsync(force: false, ct);

    private async Task LoadPersistedAsync(CancellationToken ct)
    {
        try
        {
            var raw = await settingsRepository.GetAsync(RatesKey, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw)) return;
            var stored = JsonSerializer.Deserialize<PersistedRates>(raw);
            if (stored?.UsdTo is { Count: > 0 })
            {
                _rates = new FxRates(
                    new Dictionary<string, decimal>(stored.UsdTo, StringComparer.OrdinalIgnoreCase),
                    stored.FetchedAtUtc);
            }
        }
        catch (Exception)
        {
            // Corrupt cache is not worth failing startup over — we just refetch.
        }
    }

    private async Task PersistAsync(FxRates rates, CancellationToken ct)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new PersistedRates
            {
                UsdTo = rates.UsdTo.ToDictionary(kv => kv.Key, kv => kv.Value),
                FetchedAtUtc = rates.FetchedAtUtc,
            });
            await settingsRepository.SetAsync(RatesKey, payload, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Caching is an optimization; failing to persist must not break conversion.
        }
    }

    private async Task SafeLogAsync(string message, CancellationToken ct)
    {
        try { await activityLog.LogAsync(ActivityEventType.MarketplaceLimitationEncountered, message, ct).ConfigureAwait(false); }
        catch (Exception) { /* logging must never break rendering */ }
    }

    private sealed class PersistedRates
    {
        public Dictionary<string, decimal> UsdTo { get; set; } = [];
        public DateTimeOffset FetchedAtUtc { get; set; }
    }
}
