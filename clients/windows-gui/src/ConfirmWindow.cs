using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Freefall.Windows.UI;

/// <summary>
/// Shows one engine confirm.request and answers it only when the user does.
/// Closing the window or running out the countdown is a denial.
/// </summary>
public sealed partial class ConfirmWindow : Window
{
    private const int WindowWidth = 460;
    private const int WindowHeight = 340;

    private readonly AppState _state;
    private readonly string _confirmId;
    private readonly Button _denyButton;
    private readonly TextBlock _countdownText;
    private DispatcherQueueTimer? _timer;
    private double _remaining;
    private bool _answered;

    public ConfirmWindow(AppState state, string confirmId, string summary, double countdownSeconds)
    {
        _state = state;
        _confirmId = confirmId;
        _remaining = countdownSeconds;

        Title = "VoxClick needs your permission";
        SystemBackdrop = new MicaBackdrop();
        this.SetSize(WindowWidth, WindowHeight);

        _countdownText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray)
        };

        _denyButton = new Button
        {
            Content = "Deny",
            Padding = new Thickness(24, 10, 24, 10),
            MinWidth = 120
        };
        _denyButton.Click += (_, _) => Answer(false, close: true);

        var allowButton = new Button
        {
            Content = "Allow",
            Padding = new Thickness(24, 10, 24, 10),
            MinWidth = 120,
            Background = (SolidColorBrush)Application.Current.Resources["FreefallPrimaryBrush"],
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        };
        allowButton.Click += (_, _) => Answer(true, close: true);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 12,
            Margin = new Thickness(0, 16, 0, 0)
        };
        buttons.Children.Add(_denyButton);
        buttons.Children.Add(allowButton);

        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(24) };
        stack.Children.Add(new TextBlock
        {
            Text = "Freefall wants to:",
            FontSize = 13,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray)
        });
        stack.Children.Add(new TextBlock
        {
            Text = summary,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(_countdownText);
        stack.Children.Add(buttons);

        Content = stack;

        Closed += (_, _) => Answer(false, close: false);

        // Deny is what a stray Enter or Space would press.
        Activated += (_, _) => _denyButton.Focus(FocusState.Programmatic);

        var bounds = Microsoft.UI.Windowing.DisplayArea.Primary?.WorkArea
            ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
            (bounds.Width - WindowWidth) / 2,
            (bounds.Height - WindowHeight) / 2,
            WindowWidth,
            WindowHeight));

        StartCountdown();
    }

    public static void Show(AppState state, string confirmId, string summary, double countdownSeconds)
    {
        (App.Current as App)?.GetOrCreateWindow(
            $"confirm:{confirmId}",
            () => new ConfirmWindow(state, confirmId, summary, countdownSeconds));
    }

    private void StartCountdown()
    {
        if (_remaining <= 0)
        {
            _countdownText.Text = "Deny to stop it.";
            return;
        }

        _countdownText.Text = CountdownText();
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        if (dispatcher == null)
        {
            return;
        }

        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) =>
        {
            _remaining -= 1;
            if (_remaining <= 0)
            {
                Answer(false, close: true);
                return;
            }

            _countdownText.Text = CountdownText();
        };
        _timer.Start();
    }

    private string CountdownText() => $"Denying in {Math.Ceiling(_remaining):0} seconds.";

    private void Answer(bool accept, bool close)
    {
        if (_answered)
        {
            return;
        }

        _answered = true;
        _timer?.Stop();

        // The reply goes out only here, after a user decision.
        _state.AnswerConfirm(_confirmId, accept);

        if (close)
        {
            Close();
        }
    }
}
