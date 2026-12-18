using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Freefall.Windows;

/// <summary>
/// A small always-on-top Confirm / Cancel pill shown before the autonomous
/// agent runs a destructive PowerShell command (deleting files, stopping
/// processes, shutting down, ...). Closing it, pressing Escape or letting the
/// countdown run out is a Cancel: the command is never run without an explicit
/// Confirm click.
/// </summary>
public sealed class ActionConfirmWindow : Window
{
    private const int WindowWidthDip = 460;
    private const int WindowHeightDip = 210;
    private const int CountdownSeconds = 20;

    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button _cancelButton;
    private readonly TextBlock _countdownText;
    private DispatcherQueueTimer? _timer;
    private CancellationTokenRegistration _registration;
    private int _remaining = CountdownSeconds;
    private bool _answered;

    private ActionConfirmWindow(string summary)
    {
        Title = "VoxClick needs your permission";
        SystemBackdrop = new MicaBackdrop();

        _countdownText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray)
        };

        _cancelButton = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(20, 8, 20, 8),
            MinWidth = 110
        };
        _cancelButton.Click += (_, _) => Answer(false);

        var runButton = new Button
        {
            Content = "Run",
            Padding = new Thickness(20, 8, 20, 8),
            MinWidth = 110,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 220, 38, 38)),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
        };
        runButton.Click += (_, _) => Answer(true);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(_cancelButton);
        buttons.Children.Add(runButton);

        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock
        {
            Text = "VoxClick wants to run a destructive command:",
            FontSize = 13,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = summary,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(_countdownText);
        stack.Children.Add(buttons);

        Content = stack;

        Closed += (_, _) =>
        {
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

        var area = DisplayArea.Primary?.WorkArea ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);
        var scale = 1.0;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var dpi = GetDpiForWindow(hwnd);
        if (dpi > 0) scale = dpi / 96.0;
        var physW = (int)Math.Round(WindowWidthDip * scale);
        var physH = (int)Math.Round(WindowHeightDip * scale);
        AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
            area.X + Math.Max(0, (area.Width - physW) / 2),
            area.Y + Math.Max(0, (area.Height - physH) / 2),
            physW,
            physH));

        StartCountdown();
    }

    /// <summary>
    /// Asks the user to confirm a destructive command. Safe to call from any
    /// thread; the dialog itself is created on <paramref name="dispatcher"/>.
    /// A cancelled token or a closed dialog answers false.
    /// </summary>
    public static Task<bool> AskAsync(DispatcherQueue dispatcher, string summary, CancellationToken token)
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
                var window = new ActionConfirmWindow(summary);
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
        _countdownText.Text = $"Automatically cancels in {_remaining} seconds.";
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
        _timer?.Stop();
        _result.TrySetResult(accept);
        try { Close(); } catch { }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
