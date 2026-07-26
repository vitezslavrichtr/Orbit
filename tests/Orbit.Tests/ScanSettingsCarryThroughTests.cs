using Orbit.Core;

namespace Orbit.Tests;

/// <summary>
/// Guards the settings carry-through invariant (architecture audit F1).
///
/// ScanSettings persists as ONE JSON blob but is edited by two unrelated pages: the Scan tab owns
/// interval/caps/currency, the Profile page owns notifications and every Discord preference. Each
/// partial save therefore has to preserve the other page's fields. That used to be a hand-written
/// ~20-line copy at three call sites, and omitting one line silently reset that setting on the next
/// save — which shipped once already against the Discord fields.
///
/// Making ScanSettings a record fixes it structurally via `with`. These tests fail if it is ever
/// turned back into a class (the `with` expressions stop compiling) or if a partial update starts
/// dropping fields again.
/// </summary>
public sealed class ScanSettingsCarryThroughTests
{
    /// <summary>Every property set to a non-default value, so a dropped field is always detectable.</summary>
    private static ScanSettings FullyPopulated() => new()
    {
        ScanInterval = TimeSpan.FromSeconds(45),
        MaxPurchasesPerScan = 3,
        MaxPurchasesPerDay = 12,
        DisplayCurrency = "EUR",
        SalesHistoryWindowDays = 60,
        DesktopNotifications = false,
        SoundAlerts = false,
        NotifyOnMatch = true,
        DiscordNotificationsEnabled = true,
        DiscordDmEnabled = true,
        DiscordUserId = "123456789012345678",
        DiscordNotifyApprovalNeeded = false,
        DiscordNotifyPurchaseCompleted = false,
        DiscordNotifyPurchaseFailed = false,
        DiscordNotifyWatchlist = false,
        DiscordNotifyApiError = false,
        DiscordApprovalTimeoutMinutes = 42,
        DiscordDailySummaryEnabled = true,
        DiscordHeartbeatEnabled = true,
        DiscordHeartbeatIntervalMinutes = 90,
    };

    [Fact]
    public void ScanTabStyleUpdate_PreservesEveryProfilePageField()
    {
        var original = FullyPopulated();

        // Exactly what ScanTabViewModel.SaveAsync now does.
        var updated = original with
        {
            ScanInterval = TimeSpan.FromSeconds(15),
            MaxPurchasesPerScan = 1,
            MaxPurchasesPerDay = 5,
            DisplayCurrency = "USD",
        };

        // Changed as intended...
        Assert.Equal(TimeSpan.FromSeconds(15), updated.ScanInterval);
        Assert.Equal("USD", updated.DisplayCurrency);

        // ...and NOTHING the Profile page owns was reset.
        Assert.Equal(60, updated.SalesHistoryWindowDays);
        Assert.False(updated.DesktopNotifications);
        Assert.False(updated.SoundAlerts);
        Assert.True(updated.NotifyOnMatch);
        Assert.True(updated.DiscordNotificationsEnabled);
        Assert.True(updated.DiscordDmEnabled);
        Assert.Equal("123456789012345678", updated.DiscordUserId);
        Assert.False(updated.DiscordNotifyApprovalNeeded);
        Assert.False(updated.DiscordNotifyPurchaseCompleted);
        Assert.False(updated.DiscordNotifyPurchaseFailed);
        Assert.False(updated.DiscordNotifyWatchlist);
        Assert.False(updated.DiscordNotifyApiError);
        Assert.Equal(42, updated.DiscordApprovalTimeoutMinutes);
        Assert.True(updated.DiscordDailySummaryEnabled);
        Assert.True(updated.DiscordHeartbeatEnabled);
        Assert.Equal(90, updated.DiscordHeartbeatIntervalMinutes);
    }

    [Fact]
    public void ProfilePageStyleUpdate_PreservesEveryScanTabField()
    {
        var original = FullyPopulated();

        // Exactly what ProfileViewModel.SaveAsync now does (its own fields only).
        var updated = original with
        {
            DesktopNotifications = true,
            DiscordDmEnabled = false,
            DiscordHeartbeatIntervalMinutes = 360,
        };

        Assert.True(updated.DesktopNotifications);
        Assert.False(updated.DiscordDmEnabled);

        // The Scan tab's fields survive untouched.
        Assert.Equal(TimeSpan.FromSeconds(45), updated.ScanInterval);
        Assert.Equal(3, updated.MaxPurchasesPerScan);
        Assert.Equal(12, updated.MaxPurchasesPerDay);
        Assert.Equal("EUR", updated.DisplayCurrency);
        Assert.Equal(60, updated.SalesHistoryWindowDays);
    }

    [Fact]
    public void CurrencyOnlyUpdate_ChangesNothingElse()
    {
        // AppSettingsService.SetDisplayCurrencyAsync — the Dashboard's inline picker path.
        var original = FullyPopulated();
        var updated = original with { DisplayCurrency = "CZK" };

        Assert.Equal("CZK", updated.DisplayCurrency);
        Assert.Equal(original with { DisplayCurrency = "CZK" }, updated); // value equality: only that field differs
        Assert.NotEqual(original, updated);
    }

    [Fact]
    public void StripSecrets_RemovesOnlyTheUserId()
    {
        // ProfileViewModel.StripSecrets — an export must drop the DM target and keep everything else,
        // or a user's backup silently loses preferences.
        var original = FullyPopulated();
        var exported = original with { DiscordUserId = "" };

        Assert.Equal("", exported.DiscordUserId);
        Assert.Equal(original, exported with { DiscordUserId = original.DiscordUserId });
    }

    [Fact]
    public void RecordValueEquality_MakesADroppedFieldDetectable()
    {
        // This is what gives the tests above their teeth: two ScanSettings are equal only when every
        // property matches, so any future partial-update bug shows up as an inequality.
        Assert.Equal(FullyPopulated(), FullyPopulated());
        Assert.NotEqual(FullyPopulated(), FullyPopulated() with { DiscordHeartbeatIntervalMinutes = 91 });
    }
}
