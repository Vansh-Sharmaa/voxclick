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
    public const string UnchangedFirstNotice = "That did not seem to take. Try clicking it once more, or press Next.";
    public const string UnchangedTwiceNotice = "That did not seem to take. Try the click once more, or tell me what you see.";

    public IReadOnlyList<GuideStep> Steps { get; }
    public int CurrentIndex { get; private set; }
    public bool Exited { get; private set; }
    public bool IsAwaitingScreenCheck { get; private set; }
    public string? Notice { get; private set; }
    public int UnchangedClicks { get; private set; }

    public bool IsCompleted => !Exited && CurrentIndex >= Steps.Count;
    public bool IsActive => !Exited && CurrentIndex < Steps.Count;
    public GuideStep? CurrentStep => IsActive ? Steps[CurrentIndex] : null;
    public string StepBanner => IsActive ? $"Step {CurrentIndex + 1}/{Steps.Count}" : string.Empty;

    public event Action? StateChanged;

    public GuideWalkthroughSession(IReadOnlyList<GuideStep> steps)
    {
        Steps = steps ?? throw new ArgumentNullException(nameof(steps));
    }

    private bool MatchesCurrentStep(int screenX, int screenY, string? clickedElementName, int tolerancePx)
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

        return inRect || nameMatch;
    }

    public bool HandlePointerClick(int screenX, int screenY, string? clickedElementName = null, int tolerancePx = 4)
    {
        if (!MatchesCurrentStep(screenX, screenY, clickedElementName, tolerancePx))
        {
            return false;
        }

        Advance();
        return true;
    }

    /// <summary>Matches a click on the current step without advancing yet, so
    /// the client can check whether the screen changed before moving on.</summary>
    public bool HandlePointerClickDeferred(int screenX, int screenY, string? clickedElementName = null, int tolerancePx = 4)
    {
        if (IsAwaitingScreenCheck || !MatchesCurrentStep(screenX, screenY, clickedElementName, tolerancePx))
        {
            return false;
        }

        IsAwaitingScreenCheck = true;
        return true;
    }

    /// <summary>Finishes a deferred click. An unchanged screen keeps the same
    /// step and shows a gentle retry notice; the second miss explains it.</summary>
    public bool ResolveClick(bool screenChanged)
    {
        if (!IsAwaitingScreenCheck)
        {
            return false;
        }

        IsAwaitingScreenCheck = false;
        if (screenChanged)
        {
            UnchangedClicks = 0;
            Notice = null;
            Advance();
            return true;
        }

        UnchangedClicks++;
        Notice = UnchangedClicks >= 2 ? UnchangedTwiceNotice : UnchangedFirstNotice;
        StateChanged?.Invoke();
        return false;
    }

    private void Advance()
    {
        IsAwaitingScreenCheck = false;
        UnchangedClicks = 0;
        Notice = null;
        CurrentIndex++;
        StateChanged?.Invoke();
    }

    public bool Next()
    {
        if (!IsActive) return false;
        Advance();
        return true;
    }

    public bool Skip() => Next();

    public void Exit()
    {
        if (Exited) return;
        IsAwaitingScreenCheck = false;
        Notice = null;
        Exited = true;
        StateChanged?.Invoke();
    }
}
