using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// Shows one engine confirm.request and answers it only when the user does.
/// Closing the window or running out the countdown is a denial.
/// </summary>
public sealed partial class ConfirmWindow : Window
{
    private const int WindowWidth = 480;
    private const int WindowHeightDip = 360;

    private readonly AppState _state;
    private readonly string _confirmId;
    private readonly Button _denyButton;
    private readonly TextBlock _countdownText;
    private DispatcherQueueTimer? _timer;
    private double _remaining;
    private bool _answered;
    private static readonly Dictionary<string, ConfirmWindow> Active = new();

    public ConfirmWindow(AppState state, string confirmId, string summary, double countdownSeconds)
    {
        _state = state;
        _confirmId = confirmId;
        _remaining = countdownSeconds;

        UiKit.ConfigureWindow(
            this,
            Loc.Get("confirm.title"),
            WindowWidth,
            WindowHeightDip,
            resizable: false,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        _countdownText = UiKit.Text(string.Empty, UiTextStyle.Caption, wrap: true);
        _countdownText.VerticalAlignment = VerticalAlignment.Center;

        _denyButton = UiKit.SecondaryButton(Loc.Get("confirm.deny"), () => Answer(false, close: true));
        _denyButton.MinWidth = 104;
        var allowButton = UiKit.PrimaryButton(Loc.Get("confirm.allow"), () => Answer(true, close: true));
        allowButton.MinWidth = 104;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        buttons.Children.Add(_denyButton);
        buttons.Children.Add(allowButton);

        var footer = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(_countdownText, 0);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(_countdownText);
        footer.Children.Add(buttons);

        var body = new StackPanel { Spacing = UiTokens.Space2 };
        body.Children.Add(UiKit.Text(Loc.Get("confirm.caption"), UiTextStyle.Caption));
        body.Children.Add(UiKit.Text(Loc.Get("confirm.wants"), UiTextStyle.BodyStrong));
        body.Children.Add(UiKit.Text(summary, UiTextStyle.Section, wrap: true));
        body.Children.Add(UiKit.Text(
            Loc.Get("confirm.hint"),
            UiTextStyle.Caption,
            wrap: true));

        var layout = new Grid
        {
            RowSpacing = UiTokens.Space4,
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        var badge = UiKit.IconBadge(AppIconKind.Lock, 42, accent: true);
        Grid.SetRow(badge, 0);
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(badge);
        layout.Children.Add(body);
        layout.Children.Add(footer);

        var root = UiKit.Root(layout, new Thickness(24, 22, 24, 22));
        UiKit.ApplyControlResources(root);
        Content = root;

        Closed += (_, _) =>
        {
            if (Active.TryGetValue(_confirmId, out var open) && ReferenceEquals(open, this))
            {
                Active.Remove(_confirmId);
            }
            Answer(false, close: false);
        };

        // Deny is what a stray Enter or Space would press.
        Activated += (_, _) => _denyButton.Focus(FocusState.Programmatic);

        StartCountdown();
        Active[_confirmId] = this;
    }

    public static void Show(AppState state, string confirmId, string summary, double countdownSeconds)
    {
        (App.Current as App)?.GetOrCreateWindow(
            $"confirm:{confirmId}",
            () => new ConfirmWindow(state, confirmId, summary, countdownSeconds));
    }

    /// <summary>Closes the window for a confirmation another surface already answered.</summary>
    public static void CloseIfOpen(string confirmId)
    {
        if (!Active.TryGetValue(confirmId, out var window)) return;
        window._answered = true;
        window._timer?.Stop();
        try { window.Close(); } catch { }
    }

    private void StartCountdown()
    {
        if (_remaining <= 0)
        {
            _countdownText.Text = Loc.Get("confirm.noAnswer");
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

    private string CountdownText() => Loc.Format("confirm.cancelling", $"{Math.Ceiling(_remaining):0}");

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
