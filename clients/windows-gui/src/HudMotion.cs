using System;

namespace VoxClick.Windows;

/// <summary>
/// Pure easing and interpolation math for the floating HUD (status pill and
/// click indicator). Kept free of window handles so the timing curves can be
/// unit-tested and shared by both overlay windows.
/// </summary>
public static class HudMotion
{
    /// <summary>Frame interval for the click indicator (~60 fps).</summary>
    public const int FrameMs = 16;
    /// <summary>Frame interval for the status pill (~100 fps for butter-smooth notch morphing).</summary>
    public const int PillFrameMs = 10;

    // Status pill timings (ms).
    public const int PillEnterMs = 360;
    public const int PillExitMs = 240;
    public const int PillResizeMs = 300;
    /// <summary>How far above its resting place the pill starts when it appears (DIP).</summary>
    public const double PillSlideDip = 0;

    // Click indicator timings (ms).
    public const int ClickApproachMs = 120;
    public const int ClickRippleMs = 220;
    public const int ClickTotalMs = ClickApproachMs + ClickRippleMs;
    /// <summary>If a second click follows within this window, the ring glides from the old point.</summary>
    public const int ClickGlideWindowMs = 900;

    public static double Clamp01(double t) => t < 0 ? 0 : t > 1 ? 1 : t;

    /// <summary>Decelerating curve: fast start, soft settle.</summary>
    public static double EaseOutCubic(double t)
    {
        t = Clamp01(t);
        var inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }

    public static double EaseInCubic(double t)
    {
        t = Clamp01(t);
        return t * t * t;
    }

    public static double EaseInOutCubic(double t)
    {
        t = Clamp01(t);
        return t < 0.5
            ? 4.0 * t * t * t
            : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;
    }

    /// <summary>Overshoot curve for a small pop when an element appears.</summary>
    public static double EaseOutBack(double t)
    {
        t = Clamp01(t);
        const double c1 = 1.70158;
        const double c3 = c1 + 1.0;
        var inv = t - 1.0;
        return 1.0 + c3 * inv * inv * inv + c1 * inv * inv;
    }

    /// <summary>Spring used when the notch opens.</summary>
    public static readonly SwiftSpring NotchOpenSpring = NotchSprings.Open;

    /// <summary>Spring used when the notch closes.</summary>
    public static readonly SwiftSpring NotchCloseSpring = NotchSprings.Close;

    /// <summary>Spring used for the status pill entering and resizing.</summary>
    public static readonly SwiftSpring PillSpring = NotchSprings.Content;

    /// <summary>
    /// Normalised spring response for a caller that already has a 0..1
    /// timeline: evaluates the spring across its settle time. Underdamped
    /// springs briefly overshoot 1, so callers that need a hard bound use
    /// <see cref="Clamp01"/>.
    /// </summary>
    public static double SpringProgress(double t, SwiftSpring spring)
    {
        t = Clamp01(t);
        if (t <= 0.0) return 0.0;
        if (t >= 1.0) return 1.0;
        var curve = new SpringCurve(spring);
        return curve.Evaluate(t * Math.Max(0.05, spring.SettleTime));
    }

    /// <summary>
    /// Spring response for a millisecond timeline. This is the frame-driven
    /// counterpart of <see cref="SpringProgress"/>; the motion is identical at
    /// any frame rate because the spring is evaluated, not stepped.
    /// </summary>
    public static double SpringProgress(long elapsedMs, int durationMs, SwiftSpring spring)
    {
        return SpringProgress(Progress(elapsedMs, durationMs), spring);
    }

    /// <summary>
    /// Dynamic-Island style notch curve. Backed by a real damped spring
    /// (<see cref="NotchSprings.Open"/>) so the motion has physical momentum
    /// and soft overshoot instead of a fixed quintic ease.
    /// </summary>
    public static double EaseOutNotch(double t) => SpringProgress(t, NotchOpenSpring);

    public static double Lerp(double from, double to, double t) => from + (to - from) * Clamp01(t);

    public static int LerpInt(int from, int to, double t) =>
        (int)Math.Round(Lerp(from, to, t), MidpointRounding.AwayFromZero);

    public static byte LerpByte(byte from, byte to, double t) =>
        (byte)Math.Clamp((int)Math.Round(Lerp(from, to, t), MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>Elapsed fraction of a duration, clamped to 0..1.</summary>
    public static double Progress(long elapsedMs, int durationMs)
    {
        if (durationMs <= 0) return 1.0;
        return Clamp01(elapsedMs / (double)durationMs);
    }
}
