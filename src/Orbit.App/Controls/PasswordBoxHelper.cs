using System.Windows;
using System.Windows.Controls;

namespace Orbit.App.Controls;

/// <summary>
/// MVVM-friendly binding for PasswordBox.Password, which WPF deliberately does not expose as a
/// DependencyProperty (so the plaintext value can't be read back via binding/animation
/// infrastructure or dumped in a visual-tree inspector). This mirrors it one level up via a
/// regular attached property, so secret input fields (API keys, the Discord bot token) can bind
/// to a ViewModel string while the on-screen control still masks what's typed — unlike the plain
/// TextBoxes those fields used before.
/// </summary>
public static class PasswordBoxHelper
{
    public static readonly DependencyProperty BoundPasswordProperty = DependencyProperty.RegisterAttached(
        "BoundPassword", typeof(string), typeof(PasswordBoxHelper),
        // Two things here are load-bearing, and both were wrong before — which is why typing a
        // token or API key never actually saved (the field silently stayed empty while the UI
        // still said "Saved."):
        //  1. BindsTwoWayByDefault — a custom attached-property binding with no explicit
        //     Mode=TwoWay defaults to OneWay (VM -> control only). Without this flag,
        //     OnPasswordChanged's write-back to the bound source is dropped, so the ViewModel
        //     never receives what the user typed.
        //  2. default value null (not string.Empty) — the PasswordChanged handler is only
        //     attached the first time OnBoundPasswordChanged fires, and a DP change callback does
        //     NOT fire when the incoming value equals the current one. The bound fields start at
        //     "", so a "" default made the initial bind a no-op and the handler never attached.
        //     A null default guarantees the first ""-from-binding is a real change -> callback
        //     fires -> handler hooks up.
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

    private static readonly DependencyProperty IsUpdatingProperty = DependencyProperty.RegisterAttached(
        "IsUpdating", typeof(bool), typeof(PasswordBoxHelper));

    private static readonly DependencyProperty IsAttachedProperty = DependencyProperty.RegisterAttached(
        "IsAttached", typeof(bool), typeof(PasswordBoxHelper));

    public static string GetBoundPassword(DependencyObject d) => (string)d.GetValue(BoundPasswordProperty);
    public static void SetBoundPassword(DependencyObject d, string value) => d.SetValue(BoundPasswordProperty, value);

    private static bool GetIsUpdating(DependencyObject d) => (bool)d.GetValue(IsUpdatingProperty);
    private static void SetIsUpdating(DependencyObject d, bool value) => d.SetValue(IsUpdatingProperty, value);

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box) return;

        if (!(bool)box.GetValue(IsAttachedProperty))
        {
            box.PasswordChanged += OnPasswordChanged;
            box.SetValue(IsAttachedProperty, true);
        }

        // Only push the bound value into the control when the change originated from the
        // ViewModel (e.g. a saved-and-cleared input) — not when we're the ones who just wrote
        // BoundPassword from the box's own PasswordChanged handler below, which would otherwise
        // reset the caret to the start on every keystroke.
        if (!GetIsUpdating(box) && box.Password != (string?)e.NewValue)
        {
            box.Password = (string?)e.NewValue ?? "";
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        SetIsUpdating(box, true);
        SetBoundPassword(box, box.Password);
        SetIsUpdating(box, false);
    }
}
