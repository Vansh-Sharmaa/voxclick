using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VoxClick.Windows.UI;

namespace VoxClick.Windows;

/// <summary>
/// A small always-on-top Confirm / Cancel dialog shown before the autonomous
/// agent runs a destructive PowerShell command (deleting files, stopping
/// processes, shutting down, ...). Closing it, pressing Escape or letting the
/// countdown run out is a Cancel: the command is never run without an explicit
/// Confirm click.
/// </summary>
public sealed class ActionConfirmWindow : Window
{
    private const int WindowWidthDip = 500;
    private const int WindowHeightDip = 270;
    private const int CountdownSeconds = 20;

    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button _cancelButton;
    private readonly TextBlock _countdownText;
    private DispatcherQueueTimer? _timer;
    private CancellationTokenRegistration _registration;
    private int _remaining = CountdownSeconds;
    private bool _answered;
    private static ActionConfirmWindow? _active;

    private ActionConfirmWindow(string summary, string? heading = null)
    {
        UiKit.ConfigureWindow(
            this,
            Loc.Get("actionconfirm.title"),
            WindowWidthDip,
            WindowHeightDip,
            resizable: false,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        _countdownText = UiKit.Text(string.Empty, UiTextStyle.Caption, wrap: true);
        _countdownText.VerticalAlignment = VerticalAlignment.Center;

        _cancelButton = UiKit.SecondaryButton(Loc.Get("common.cancel"), () => Answer(false));
        _cancelButton.MinWidth = 100;
        var runButton = UiKit.PrimaryButton(Loc.Get("actionconfirm.run"), () => Answer(true));
        runButton.MinWidth = 100;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        buttons.Children.Add(_cancelButton);
        buttons.Children.Add(runButton);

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

        var textStack = new StackPanel { Spacing = UiTokens.Space2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(UiKit.Text(heading ?? Loc.Get("actionconfirm.heading"), UiTextStyle.Meta, wrap: true));
        var summaryText = UiKit.Text(summary, UiTextStyle.BodyStrong, wrap: true);
        summaryText.MaxLines = 4;
        summaryText.TextTrimming = TextTrimming.CharacterEllipsis;
        textStack.Children.Add(summaryText);

        var header = new Grid { ColumnSpacing = UiTokens.Space3 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var badge = UiKit.IconBadge(AppIconKind.Alert, 40, accent: true);
        Grid.SetColumn(badge, 0);
        Grid.SetColumn(textStack, 1);
        header.Children.Add(badge);
        header.Children.Add(textStack);

        var layout = new Grid
        {
            RowSpacing = UiTokens.Space4,
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(footer, 1);
        layout.Children.Add(header);
        layout.Children.Add(footer);

        var root = UiKit.Root(layout, new Thickness(24, 20, 24, 20));
        UiKit.ApplyControlResources(root);
        Content = root;

        Closed += (_, _) =>
        {
            if (ReferenceEquals(_active, this)) _active = null;
            _timer?.Stop();
            _registration.Dispose();
            if (!_answered)
            {
                _answered = true;
                _result.TrySetResult(false);
            }
        };

        // Cancel has focus: a stray Enter or Space cancels, never runs.
        Activated += (_, _) => _cancelButton.Focus(FocusState.Programmatic);

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMinimizable = false;
            p.IsMaximizable = false;
        }

        StartCountdown();
        _active = this;
    }

    /// <summary>True while a Confirm/Cancel dialog is open and unanswered.</summary>
    public static bool HasPending => _active != null && !_active._answered;

    /// <summary>
    /// Answers the open Confirm/Cancel dialog from typed or spoken words.
    /// Returns false when no dialog is open or the words are not a short yes/no.
    /// </summary>
    public static bool TryAnswerPending(string text, out bool accepted)
    {
        accepted = false;
        var active = _active;
        if (active == null || active._answered) return false;
        if (!ConfirmPhrase.TryParse(text, out var accept)) return false;
        active.Answer(accept);
        accepted = accept;
        return true;
    }

    /// <summary>
    /// Asks the user to confirm a destructive command. Safe to call from any
    /// thread; the dialog itself is created on <paramref name="dispatcher"/>.
    /// A cancelled token or a closed dialog answers false.
    /// </summary>
    public static Task<bool> AskAsync(DispatcherQueue dispatcher, string summary, CancellationToken token)
        => AskAsync(dispatcher, summary, token, null);

    public static Task<bool> AskAsync(
        DispatcherQueue dispatcher,
        string summary,
        CancellationToken token,
        string? heading)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (token.IsCancellationRequested)
        {
            tcs.TrySetResult(false);
            return tcs.Task;
        }

        var enqueued = dispatcher.TryEnqueue(() =>
        {
            try
            {
                var window = new ActionConfirmWindow(summary, heading);
                window._registration = token.Register(() =>
                    dispatcher.TryEnqueue(() =>
                    {
                        if (!window._answered)
                        {
                            window._answered = true;
                            window._result.TrySetResult(false);
                            try { window.Close(); } catch { }
                        }
                    }));
                window._result.Task.ContinueWith(t => tcs.TrySetResult(t.Result && !token.IsCancellationRequested), TaskScheduler.Default);
                window.Activate();
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });

        if (!enqueued)
        {
            tcs.TrySetResult(false);
        }

        return tcs.Task;
    }

    private void StartCountdown()
    {
        _countdownText.Text = Loc.Format("actionconfirm.countdown", _remaining);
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
                Answer(false);
                return;
            }

            _countdownText.Text = $"Automatically cancels in {_remaining} seconds.";
        };
        _timer.Start();
    }

    private void Answer(bool accept)
    {
        if (_answered)
        {
            return;
        }

        _answered = true;
        if (ReferenceEquals(_active, this)) _active = null;
        _timer?.Stop();
        _result.TrySetResult(accept);
        try { Close(); } catch { }
    }
}
