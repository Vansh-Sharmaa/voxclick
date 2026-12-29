using System;

namespace VoxClick.Windows;

/// <summary>
/// Damped-spring parameters in the SwiftUI style: how long the spring takes
/// to complete one undamped oscillation (<see cref="Response"/>, seconds) and
/// how much that oscillation is damped (<see cref="DampingFraction"/>).
/// Pure math, no window handles, so it can be unit-tested and reused by any
/// animated surface.
/// </summary>
public readonly record struct SwiftSpring(double Response, double DampingFraction)
{
    /// <summary>Undamped natural period in seconds (2π / ω₀).</summary>
    public double Period => 2.0 * Math.PI * Math.Sqrt(Math.Max(Response, 1e-6) / (2.0 * Math.PI));

    /// <summary>Angular frequency ω₀ (radians per second).</summary>
    public double AngularFrequency => 2.0 * Math.PI / Math.Max(Response, 1e-6);

    public double DampingRatio => Math.Max(0.0, DampingFraction);

    /// <summary>Seconds until the step response first stays within 0.1% of its target.</summary>
    public double SettleTime => SpringCurve.SettleSeconds(this, 1e-3);

    public bool IsValid => Response > 0 && DampingFraction > 0;
}

/// <summary>
/// Closed-form solution of the damped harmonic oscillator. A spring can be
/// evaluated at any time instead of being stepped frame by frame, which makes
/// the motion identical regardless of frame rate and lets the UI re-target
/// mid-flight without losing momentum.
/// </summary>
public sealed class SpringCurve
{
    private readonly SwiftSpring _spring;

    public SpringCurve(SwiftSpring spring)
    {
        if (!spring.IsValid) throw new ArgumentOutOfRangeException(nameof(spring));
        _spring = spring;
    }

    public SwiftSpring Spring => _spring;

    /// <summary>
    /// Normalised step response from 0 to 1 with zero initial velocity.
    /// Underdamped springs overshoot past 1 before settling.
    /// </summary>
    public double Evaluate(double timeSeconds) => Evaluate(timeSeconds, 0.0, 1.0, 0.0);

    /// <summary>Step response for a spring moving from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public double Evaluate(double timeSeconds, double from, double to)
        => Evaluate(timeSeconds, from, to, 0.0);

    /// <summary>
    /// Value at <paramref name="timeSeconds"/> for a spring starting at
    /// <paramref name="from"/> with initial velocity <paramref name="velocity"/>
    /// (units per second) and resting at <paramref name="to"/>.
    /// </summary>
    public double Evaluate(double timeSeconds, double from, double to, double velocity)
    {
        if (timeSeconds <= 0.0) return from;

        var x0 = from - to;
        var v0 = velocity;
        var w0 = _spring.AngularFrequency;
        var z = _spring.DampingRatio;

        double x;
        if (Math.Abs(z - 1.0) < 1e-6)
        {
            // Critically damped: x(t) = e^(-ω₀t) (x₀ + (v₀ + ω₀x₀) t)
            var e = Math.Exp(-w0 * timeSeconds);
            x = e * (x0 + (v0 + w0 * x0) * timeSeconds);
        }
        else if (z < 1.0)
        {
            // Underdamped: ωd = ω₀ √(1-ζ²)
            var wd = w0 * Math.Sqrt(1.0 - z * z);
            var e = Math.Exp(-z * w0 * timeSeconds);
            var cos = Math.Cos(wd * timeSeconds);
            var sin = Math.Sin(wd * timeSeconds);
            x = e * (x0 * cos + ((v0 + z * w0 * x0) / wd) * sin);
        }
        else
        {
            // Overdamped: two real roots r1, r2.
            var root = Math.Sqrt(z * z - 1.0);
            var r1 = -w0 * (z - root);
            var r2 = -w0 * (z + root);
            var a = (v0 - r2 * x0) / (r1 - r2);
            var b = x0 - a;
            x = a * Math.Exp(r1 * timeSeconds) + b * Math.Exp(r2 * timeSeconds);
        }

        return to + x;
    }

    /// <summary>Velocity (units per second) at <paramref name="timeSeconds"/>.</summary>
    public double VelocityAt(double timeSeconds, double from, double to, double velocity = 0.0)
    {
        const double h = 1e-4;
        var a = Evaluate(timeSeconds - h, from, to, velocity);
        var b = Evaluate(timeSeconds + h, from, to, velocity);
        return (b - a) / (2.0 * h);
    }

    /// <summary>Precomputes a uniform sample table for frame-driven playback.</summary>
    public double[] Samples(double durationSeconds, int count)
    {
        if (count <= 0) return Array.Empty<double>();
        var samples = new double[count];
        var span = Math.Max(durationSeconds, 1e-6);
        for (var i = 0; i < count; i++)
        {
            samples[i] = Evaluate(span * i / Math.Max(1, count - 1));
        }
        return samples;
    }

    /// <summary>Seconds until the curve stays within <paramref name="epsilon"/> of the target.</summary>
    public static double SettleSeconds(SwiftSpring spring, double epsilon = 1e-3)
    {
        if (!spring.IsValid) return 0.0;
        var curve = new SpringCurve(spring);
        var w0 = spring.AngularFrequency;
        var z = spring.DampingRatio;

        // Start from an analytic envelope that guarantees the remaining
        // oscillation is smaller than epsilon.
        double t;
        if (Math.Abs(z - 1.0) < 1e-6)
        {
            // Critical: e^(-ω₀t) (1 + ω₀t) is strictly decreasing.
            t = 1.0 / w0;
            while (t < 60.0 && Math.Exp(-w0 * t) * (1.0 + w0 * t) > epsilon) t += 0.005;
        }
        else if (z < 1.0)
        {
            // Underdamped: envelope e^(-ζω₀t)(1 + ζω₀/ωd).
            var wd = w0 * Math.Sqrt(1.0 - z * z);
            var factor = 1.0 + z * w0 / wd;
            t = Math.Log(factor / epsilon) / (z * w0);
        }
        else
        {
            // Overdamped: |x(t)| <= (|A| + |B|) e^(r1 t), r1 is the slow root.
            var root = Math.Sqrt(z * z - 1.0);
            var r1 = -w0 * (z - root);
            var r2 = -w0 * (z + root);
            var a = r2 / (r1 - r2);
            var b = -1.0 - a;
            t = Math.Log((Math.Abs(a) + Math.Abs(b)) / epsilon) / Math.Max(-r1, 1e-6);
        }

        // Verify the curve actually stays in the band for a short window; if
        // not, extend until it does. The analytic bound makes this at most a
        // couple of corrections.
        while (t < 60.0)
        {
            var inBand = true;
            for (var i = 0; i <= 40; i++)
            {
                if (Math.Abs(curve.Evaluate(t + i * 0.01) - 1.0) > epsilon) { inBand = false; break; }
            }
            if (inBand) return t;
            t += 0.01;
        }
        return 60.0;
    }
}

/// <summary>
/// A live spring value that can be re-targeted at any moment. Uses absolute
/// time (seconds) so motion does not depend on a timer's tick cadence.
/// </summary>
public sealed class SpringValue
{
    private readonly SpringCurve _curve;
    private readonly double _timeScale;

    public SpringValue(double initial, SwiftSpring spring, double nowSeconds = 0.0)
    {
        if (!spring.IsValid) throw new ArgumentOutOfRangeException(nameof(spring));
        _curve = new SpringCurve(spring);
        _timeScale = 1.0;
        From = initial;
        Target = initial;
        Velocity = 0.0;
        StartsAt = nowSeconds;
        EndsAt = nowSeconds;
    }

    public SwiftSpring Spring => _curve.Spring;
    public SpringCurve Curve => _curve;
    public double From { get; private set; }
    public double Target { get; private set; }
    public double Velocity { get; private set; }
    public double StartsAt { get; private set; }
    public double EndsAt { get; private set; }

    public bool IsSettled(double nowSeconds) => nowSeconds >= EndsAt;

    public double ValueAt(double nowSeconds)
    {
        if (nowSeconds >= EndsAt) return Target;
        if (nowSeconds <= StartsAt) return From;
        return _curve.Evaluate(nowSeconds - StartsAt, From, Target, Velocity);
    }

    public double VelocityAt(double nowSeconds)
    {
        if (nowSeconds >= EndsAt) return 0.0;
        if (nowSeconds <= StartsAt) return Velocity;
        return _curve.VelocityAt(nowSeconds - StartsAt, From, Target, Velocity);
    }

    /// <summary>
    /// Re-targets the spring at <paramref name="nowSeconds"/>, preserving the
    /// current value and velocity so the motion never jumps or loses momentum.
    /// </summary>
    public void Move(double target, double nowSeconds)
    {
        var current = ValueAt(nowSeconds);
        var velocity = VelocityAt(nowSeconds);
        From = current;
        Target = target;
        Velocity = velocity;
        StartsAt = nowSeconds;
        var settle = Math.Max(0.05, _curve.Spring.SettleTime);
        EndsAt = nowSeconds + settle / _timeScale;
    }

    /// <summary>Jumps immediately without animating (used for reduced motion).</summary>
    public void Snap(double value, double nowSeconds)
    {
        From = Target = value;
        Velocity = 0.0;
        StartsAt = EndsAt = nowSeconds;
    }
}

/// <summary>
/// Named spring presets for the notch and pill, mirroring the feel of a
/// hardware notch. All values are (Response seconds, DampingFraction).
/// </summary>
public static class NotchSprings
{
    /// <summary>Notch expanding open — quick, slightly springy.</summary>
    public static readonly SwiftSpring Open = new(0.34, 0.78);
    /// <summary>Notch collapsing closed — tighter, no visible bounce.</summary>
    public static readonly SwiftSpring Close = new(0.26, 0.90);
    /// <summary>Content inside the notch settling into place.</summary>
    public static readonly SwiftSpring Content = new(0.30, 0.86);
    /// <summary>Text input opening.</summary>
    public static readonly SwiftSpring TextInputOpen = new(0.32, 0.82);
    /// <summary>Buttons and controls.</summary>
    public static readonly SwiftSpring Control = new(0.22, 0.90);
    /// <summary>Island (collapsed pill) opening — bouncier.</summary>
    public static readonly SwiftSpring IslandOpen = new(0.36, 0.72);
    /// <summary>Island closing.</summary>
    public static readonly SwiftSpring IslandClose = new(0.24, 0.92);
    /// <summary>Island content fade/scale.</summary>
    public static readonly SwiftSpring IslandContent = new(0.28, 0.84);

    /// <summary>Delay before island content starts.</summary>
    public const double IslandContentDelaySeconds = 0.06;
    /// <summary>Seconds for island content to leave.</summary>
    public const double IslandContentOutSeconds = 0.16;
    /// <summary>Initial scale of island content when it arrives.</summary>
    public const double IslandContentScale = 0.6;

    /// <summary>Motion table used by frame-driven surfaces.</summary>
    public const int CompositorGroups = 8;
    public const int CompositorPerGroup = 8;
    public const int CompositorSlots = 64;
    public const int CompositorSamples = 48;

    /// <summary>All presets, for validation and tests.</summary>
    public static readonly (string Name, SwiftSpring Spring)[] All =
    {
        (nameof(Open), Open),
        (nameof(Close), Close),
        (nameof(Content), Content),
        (nameof(TextInputOpen), TextInputOpen),
        (nameof(Control), Control),
        (nameof(IslandOpen), IslandOpen),
        (nameof(IslandClose), IslandClose),
        (nameof(IslandContent), IslandContent),
    };
}

/// <summary>
/// Precomputed spring samples addressed by a slot index, for surface code that
/// plays many simultaneous animations from one table (no per-frame trig).
/// </summary>
public sealed class CompositorSpringTable
{
    private readonly double[][] _curves;
    private readonly double _durationSeconds;

    public CompositorSpringTable(SwiftSpring spring, int slots = NotchSprings.CompositorSlots, int samples = NotchSprings.CompositorSamples)
    {
        if (!spring.IsValid) throw new ArgumentOutOfRangeException(nameof(spring));
        if (slots <= 0) throw new ArgumentOutOfRangeException(nameof(slots));
        if (samples < 2) throw new ArgumentOutOfRangeException(nameof(samples));
        _durationSeconds = Math.Max(0.05, spring.SettleTime);
        var curve = new SpringCurve(spring);
        _curves = new double[slots][];
        for (var s = 0; s < slots; s++)
        {
            _curves[s] = curve.Samples(_durationSeconds, samples);
        }
        Slots = slots;
        SamplesPerSlot = samples;
    }

    public int Slots { get; }
    public int SamplesPerSlot { get; }
    public double DurationSeconds => _durationSeconds;

    /// <summary>Linearly interpolates the precomputed sample for <paramref name="slot"/>.</summary>
    public double Sample(int slot, double normalizedProgress)
    {
        var curve = _curves[Math.Clamp(slot, 0, _curves.Length - 1)];
        var p = Math.Clamp(normalizedProgress, 0.0, 1.0) * (curve.Length - 1);
        var i = (int)p;
        var frac = p - i;
        if (i >= curve.Length - 1) return curve[^1];
        return curve[i] + (curve[i + 1] - curve[i]) * frac;
    }
}
