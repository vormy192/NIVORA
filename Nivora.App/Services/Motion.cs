using System.Windows;
using System.Windows.Media.Animation;

namespace Nivora.App.Services;

/// <summary>
/// Animation policy: 150–250 ms transitions, disabled when the user turns animations off
/// in NIVORA or when Windows "Animation effects" (Reduce Motion) is off.
/// </summary>
public static class Motion
{
    private static bool _userEnabled = true;

    public static event Action? Changed;

    public static bool SystemAllowsAnimation => SystemParameters.ClientAreaAnimation;

    public static bool Enabled => _userEnabled && SystemAllowsAnimation;

    public static void SetUserEnabled(bool enabled)
    {
        if (_userEnabled == enabled) return;
        _userEnabled = enabled;
        Changed?.Invoke();
    }

    public static Duration Short => new(TimeSpan.FromMilliseconds(Enabled ? 160 : 0));
    public static Duration Medium => new(TimeSpan.FromMilliseconds(Enabled ? 220 : 0));

    public static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Animates a double property, or sets it instantly when motion is reduced.</summary>
    public static void To(UIElement target, DependencyProperty property, double to, double ms = 220, double? from = null)
    {
        if (!Enabled)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut };
        if (from is double f) a.From = f;
        target.BeginAnimation(property, a);
    }

    public static void To(Animatable target, DependencyProperty property, double to, double ms = 220)
    {
        if (!Enabled)
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }
        target.BeginAnimation(property, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = EaseOut });
    }
}
