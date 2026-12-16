using System;
using Microsoft.UI.Dispatching;
using Freefall.Windows.UI;

namespace Freefall.Windows;

public sealed class OnboardingManager
{
    private AppState? _state;
    private OnboardingWindow? _window;
    private readonly DispatcherQueue _dispatcher;

    public OnboardingManager()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
    }

    public void Initialize(AppState state)
    {
        _state = state;
    }

    public void ShowIfNeeded()
    {
        if (_state == null) return;
        
        if (!_state.Onboarded)
        {
            Show();
        }
    }

    public void Show()
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_window == null)
            {
                _window = new OnboardingWindow(_state!);
                _window.Closed += (s, e) => _window = null;
            }
            _window.Activate();
        });
    }

    public void Hide()
    {
        _dispatcher.TryEnqueue(() =>
        {
            _window?.Close();
            _window = null;
        });
    }
}