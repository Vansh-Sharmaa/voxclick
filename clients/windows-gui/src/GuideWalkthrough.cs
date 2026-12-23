using System;
using System.Collections.Generic;
using Windows.Graphics;

namespace VoxClick.Windows;

public sealed record GuideStep(string Instruction, RectInt32 TargetRect, string? ElementName = null);

/// <summary>
/// Multi-step Guide mode walkthrough state machine.
/// Advances only on a matching click inside the marked control (or matching UIA
/// element name), explicit Next/Skip, or Exit. Wrong clicks never advance.
/// </summary>
public sealed class GuideWalkthroughSession
{
    public IReadOnlyList<GuideStep> Steps { get; }
    public int CurrentIndex { get; private set; }
    public bool Exited { get; private set; }

    public bool IsCompleted => !Exited && CurrentIndex >= Steps.Count;
    public bool IsActive => !Exited && CurrentIndex < Steps.Count;
    public GuideStep? CurrentStep => IsActive ? Steps[CurrentIndex] : null;
    public string StepBanner => IsActive ? $"Step {CurrentIndex + 1}/{Steps.Count}" : string.Empty;

    public event Action? StateChanged;

    public GuideWalkthroughSession(IReadOnlyList<GuideStep> steps)
    {
        Steps = steps ?? throw new ArgumentNullException(nameof(steps));
    }

    public bool HandlePointerClick(int screenX, int screenY, string? clickedElementName = null, int tolerancePx = 4)
    {
        if (!IsActive) return false;
        var step = Steps[CurrentIndex];
        var rect = step.TargetRect;
        var inRect = rect.Width > 0 && rect.Height > 0
            && screenX >= rect.X - tolerancePx
            && screenX < rect.X + rect.Width + tolerancePx
            && screenY >= rect.Y - tolerancePx
            && screenY < rect.Y + rect.Height + tolerancePx;

        var nameMatch = !string.IsNullOrWhiteSpace(step.ElementName)
            && !string.IsNullOrWhiteSpace(clickedElementName)
            && string.Equals(step.ElementName.Trim(), clickedElementName.Trim(), StringComparison.OrdinalIgnoreCase);

        if (!inRect && !nameMatch)
        {
            return false;
        }

        CurrentIndex++;
        StateChanged?.Invoke();
        return true;
    }

    public bool Next()
    {
        if (!IsActive) return false;
        CurrentIndex++;
        StateChanged?.Invoke();
        return true;
    }

    public bool Skip() => Next();

    public void Exit()
    {
        if (Exited) return;
        Exited = true;
        StateChanged?.Invoke();
    }
}
