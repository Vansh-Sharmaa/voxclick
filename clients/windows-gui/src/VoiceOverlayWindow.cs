using System;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Freefall.Windows;

/// <summary>
/// Hex-style always-on-top floating voice pill at top-center of the screen.
/// </summary>
public sealed class VoiceOverlayWindow : Window
{
    private readonly TextBlock _waveText;
    private readonly Border _transcriptPill;
    private readonly TextBlock _transcriptText;

    public VoiceOverlayWindow()
    {
        Title = "VoxClick Voice";
        var root = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Colors.Transparent)
        };

        _waveText = new TextBlock
        {
            Text = "● ○ ○  Listening...",
            FontSize = 14,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var wavePill = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(240, 22, 22, 26)),
            BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(180, 70, 70, 80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(20, 10, 20, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _waveText
        };

        _transcriptText = new TextBlock
        {
            Text = "",
            FontSize = 14,
            Foreground = new SolidColorBrush(Colors.White),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        _transcriptPill = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(240, 22, 22, 26)),
            BorderBrush = new SolidColorBrush(global::Windows.UI.Color.FromArgb(180, 70, 70, 80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 10, 18, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _transcriptText
        };

        root.Children.Add(wavePill);
        root.Children.Add(_transcriptPill);
        Content = root;

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMinimizable = false;
            p.IsMaximizable = false;
            p.SetBorderAndTitleBar(false, false);
        }

        var area = DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        int w = 460;
        int h = 120;
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + 18, w, h));
    }

    public void SetWave(string text)
    {
        DispatcherQueue.TryEnqueue(() => _waveText.Text = text);
    }

    public void ShowTranscript(string text)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _waveText.Text = "✓  Done";
            _transcriptText.Text = text;
            _transcriptPill.Visibility = Visibility.Visible;
        });
    }

    public void ShowStatus(string header, string message)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _waveText.Text = header;
            _transcriptText.Text = message;
            _transcriptPill.Visibility = Visibility.Visible;
        });
    }
}
