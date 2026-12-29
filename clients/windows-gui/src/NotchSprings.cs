using System;

namespace VoxClick.Windows;

/// <summary>
/// Stiffness/damping pair for a velocity-integrated damped spring.
/// Unlike <see cref="SwiftSpring"/> (response / damping fraction and a
/// closed-form solution), this is the raw physical form used by the notch
/// shell: stiffness k (1/s²) and damping d (1/s).
/// </summary>
public readonly record struct SpringParams(double Stiffness, double Damping)
{
    public bool IsValid => Stiffness > 0 && Damping > 0;

    /// <summary>Critical damping for this stiffness: 2·√k.</summary>
    public double CriticalDamping => 2.0 * Math.Sqrt(Math.Max(Stiffness, 1e-6));
}

/// <summary>
/// Frame-stepped damped spring for a single scalar (the v2 notch engine).
/// Integrates velocity with a semi-implicit Euler step, clamps dt to 50 ms
/// (and substeps long frames) so the motion stays stable even if the compositor
/// hitches. Safe to re-target any frame; momentum is preserved.
/// </summary>
public sealed class SpringValue2
{
    /// <summary>Largest single integration step, seconds.</summary>
    public const double MaxStepSeconds = 0.05;
    private const double IntegrationSubstepSeconds = 1.0 / 120.0;

    public SpringValue2(double initial = 0.0, double stiffness = 290.0, double damping = 26.5)
    {
        Position = initial;
        Target = initial;
        Velocity = 0.0;
        Stiffness = stiffness > 0 ? stiffness : 290.0;
        Damping = damping > 0 ? damping : 26.5;
    }

    public SpringValue2(double initial, SpringParams parameters)
        : this(initial, parameters.Stiffness, parameters.Damping)
    {
    }

    public double Position { get; set; }
    public double Velocity { get; set; }
    public double Target { get; set; }
    public double Stiffness { get; set; }
    public double Damping { get; set; }

    /// <summary>Alias for <see cref="Position"/> for call sites that read current value.</summary>
    public double Value => Position;

    /// <summary>True once the spring is within a hair of its target and at rest.</summary>
    public bool IsSettled => Math.Abs(Target - Position) < 0.001 && Math.Abs(Velocity) < 0.001;

    /// <summary>Re-targets the spring without discarding current momentum.</summary>
    public void MoveTo(double target) => Target = target;

    /// <summary>Jumps straight to a value with no animation (reduced motion).</summary>
    public void Snap(double value)
    {
        Position = value;
        Target = value;
        Velocity = 0.0;
    }

    /// <summary>Integrates one frame. Returns the updated position.</summary>
    public double Step(double dt)
    {
        if (dt <= 0.0 || double.IsNaN(dt) || double.IsInfinity(dt)) return Position;
        var clamped = Math.Min(dt, MaxStepSeconds);

        // Substep long frames for stable, frame-rate independent motion.
        var remaining = clamped;
        while (remaining > 1e-9)
        {
            var h = Math.Min(remaining, IntegrationSubstepSeconds);
            var accel = (Target - Position) * Stiffness - Velocity * Damping;
            Velocity += accel * h;
            Position += Velocity * h;
            remaining -= h;
        }

        if (Math.Abs(Target - Position) < 0.0005 && Math.Abs(Velocity) < 0.01)
        {
            Position = Target;
            Velocity = 0.0;
        }
        return Position;
    }
}

/// <summary>
/// Morphing rectangle driven by three independent <see cref="SpringValue2"/>
/// channels: width, height and corner radius. Used by the notch shell so the
/// pill grows/shrinks and its radii morph with real spring momentum.
/// </summary>
public sealed class SpringRect
{
    public SpringRect(double width, double height, double cornerRadius, SpringParams parameters)
    {
        var p = parameters.IsValid ? parameters : NotchSpringPresets.Open;
        Width = new SpringValue2(width, p);
        Height = new SpringValue2(height, p);
        CornerRadius = new SpringValue2(cornerRadius, p);
    }

    public SpringRect(double width, double height, double cornerRadius, double stiffness = 290.0, double damping = 26.5)
        : this(width, height, cornerRadius, new SpringParams(stiffness, damping))
    {
    }

    public SpringValue2 Width { get; }
    public SpringValue2 Height { get; }
    public SpringValue2 CornerRadius { get; }

    public double CurrentWidth => Width.Position;
    public double CurrentHeight => Height.Position;
    public double CurrentCornerRadius => CornerRadius.Position;

    public bool IsSettled => Width.IsSettled && Height.IsSettled && CornerRadius.IsSettled;

    /// <summary>Re-targets width/height/radius, preserving each channel's velocity.</summary>
    public void MoveTo(double targetWidth, double targetHeight, double targetCornerRadius)
    {
        Width.MoveTo(targetWidth);
        Height.MoveTo(targetHeight);
        CornerRadius.MoveTo(targetCornerRadius);
    }

    /// <summary>Changes the spring feel (e.g. switch from Open to Close preset) without a jump.</summary>
    public void SetSpring(SpringParams parameters)
    {
        if (!parameters.IsValid) return;
        Width.Stiffness = parameters.Stiffness;
        Width.Damping = parameters.Damping;
        Height.Stiffness = parameters.Stiffness;
        Height.Damping = parameters.Damping;
        CornerRadius.Stiffness = parameters.Stiffness;
        CornerRadius.Damping = parameters.Damping;
    }

    /// <summary>Snaps all channels immediately (reduced motion / startup).</summary>
    public void Snap(double width, double height, double cornerRadius)
    {
        Width.Snap(width);
        Height.Snap(height);
        CornerRadius.Snap(cornerRadius);
    }

    /// <summary>Steps all three channels for one frame.</summary>
    public void Step(double dt)
    {
        Width.Step(dt);
        Height.Step(dt);
        CornerRadius.Step(dt);
    }
}

/// <summary>
/// Named spring presets for the v2 notch. Kept in a distinct type from the
/// existing <see cref="NotchSprings"/> response/damping presets in
/// SpringMotion.cs so both engines can coexist.
/// </summary>
public static class NotchSpringPresets
{
    /// <summary>Shell expanding open — quick, slightly springy.</summary>
    public static readonly SpringParams Open = new(290.0, 26.5);
    /// <summary>Shell collapsing closed — tighter, critically damped.</summary>
    public static readonly SpringParams Close = new(290.0, 34.0);
    /// <summary>Content settling inside the shell.</summary>
    public static readonly SpringParams Content = new(220.0, 28.0);
    /// <summary>Segmented tab thumb sliding between pages.</summary>
    public static readonly SpringParams Tab = new(320.0, 30.0);
    /// <summary>Corner glow / accent bloom intensity.</summary>
    public static readonly SpringParams Glow = new(120.0, 16.0);
    /// <summary>Drag-to-resize grip following the pointer.</summary>
    public static readonly SpringParams Grip = new(260.0, 32.0);
    /// <summary>Working sweep travelling highlight.</summary>
    public static readonly SpringParams Sweep = new(160.0, 22.0);

    public static readonly (string Name, SpringParams Params)[] All =
    {
        (nameof(Open), Open),
        (nameof(Close), Close),
        (nameof(Content), Content),
        (nameof(Tab), Tab),
        (nameof(Glow), Glow),
        (nameof(Grip), Grip),
        (nameof(Sweep), Sweep),
    };
}
