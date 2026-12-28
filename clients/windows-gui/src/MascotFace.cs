using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows;

/// <summary>
/// Builds and animates a cute mascot character face (expressive eyes
/// with specular catchlights, rosy blush cheeks, and reactive mouth).
/// </summary>
internal sealed class MascotFace
{
    public StackPanel Root { get; }
    private readonly Border _leftEye;
    private readonly Border _rightEye;
    private readonly Border _leftShine;
    private readonly Border _rightShine;
    private readonly Border _leftCheek;
    private readonly Border _rightCheek;
    private readonly Border _mouth;
    private readonly TranslateTransform _tx = new();

    public MascotFace(double scale = 1.0)
    {
        _leftShine = new Border
        {
            Width = 2.6 * scale,
            Height = 2.6 * scale,
            CornerRadius = new CornerRadius(1.3 * scale),
            Background = Brush(0xEE, 0xFF, 0xFF, 0xFF),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(1.2 * scale, 1.2 * scale, 0, 0),
        };
        _rightShine = new Border
        {
            Width = 2.6 * scale,
            Height = 2.6 * scale,
            CornerRadius = new CornerRadius(1.3 * scale),
            Background = Brush(0xEE, 0xFF, 0xFF, 0xFF),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(1.2 * scale, 1.2 * scale, 0, 0),
        };

        _leftEye = new Border
        {
            Width = 6.5 * scale,
            Height = 8.2 * scale,
            CornerRadius = new CornerRadius(3.25 * scale),
            Background = Brush(0xFF, 0xF8, 0xFA, 0xFC),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _leftShine,
        };
        _rightEye = new Border
        {
            Width = 6.5 * scale,
            Height = 8.2 * scale,
            CornerRadius = new CornerRadius(3.25 * scale),
            Background = Brush(0xFF, 0xF8, 0xFA, 0xFC),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _rightShine,
        };

        var eyesRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5.0 * scale,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        eyesRow.Children.Add(_leftEye);
        eyesRow.Children.Add(_rightEye);

        _leftCheek = new Border
        {
            Width = 5.2 * scale,
            Height = 2.8 * scale,
            CornerRadius = new CornerRadius(1.4 * scale),
            Background = Brush(0x6E, 0xFF, 0x6B, 0x8B),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _rightCheek = new Border
        {
            Width = 5.2 * scale,
            Height = 2.8 * scale,
            CornerRadius = new CornerRadius(1.4 * scale),
            Background = Brush(0x6E, 0xFF, 0x6B, 0x8B),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _mouth = new Border
        {
            Width = 6.2 * scale,
            Height = 2.4 * scale,
            CornerRadius = new CornerRadius(0.5 * scale, 0.5 * scale, 2.2 * scale, 2.2 * scale),
            Background = Brush(0xDD, 0xFA, 0xFA, 0xFA),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var lowerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2.5 * scale,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        lowerRow.Children.Add(_leftCheek);
        lowerRow.Children.Add(_mouth);
        lowerRow.Children.Add(_rightCheek);

        Root = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 1.6 * scale,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = _tx,
        };
        Root.Children.Add(eyesRow);
        Root.Children.Add(lowerRow);
    }

    public void Update(
        HudState state,
        int phase,
        double level,
        bool blinking,
        bool heart = false,
        bool musicPlaying = false,
        string outfit = "None",
        string voiceStyle = "")
    {
        if (heart)
        {
            var pink = Brush(0xFF, 0xFF, 0x5E, 0x8E);
            _leftEye.Background = pink;
            _rightEye.Background = pink;
            _leftEye.Width = 7; _rightEye.Width = 7;
            _leftEye.Height = 6; _rightEye.Height = 6;
            _leftShine.Visibility = Visibility.Visible;
            _rightShine.Visibility = Visibility.Visible;
            _leftCheek.Opacity = 1.0;
            _rightCheek.Opacity = 1.0;
            _mouth.Width = 7.5; _mouth.Height = 3.0;
            _tx.X = 0; _tx.Y = -0.8;
            return;
        }

        if (blinking)
        {
            _leftEye.Width = 6.8; _rightEye.Width = 6.8;
            _leftEye.Height = 1.6; _rightEye.Height = 1.6;
            _leftEye.CornerRadius = new CornerRadius(1);
            _rightEye.CornerRadius = new CornerRadius(1);
            _leftShine.Visibility = Visibility.Collapsed;
            _rightShine.Visibility = Visibility.Collapsed;
            _tx.X = 0; _tx.Y = 0;
            return;
        }

        var eyeColor = state switch
        {
            HudState.Done => Brush(0xFF, 0x30, 0xD1, 0x58),
            HudState.NeedsPermission => Brush(0xFF, 0xFF, 0xD6, 0x0A),
            HudState.Error => Brush(0xFF, 0xFF, 0x45, 0x3A),
            _ => Brush(0xFF, 0xFA, 0xFA, 0xFC),
        };
        if (outfit == "Shades") eyeColor = Brush(0xFF, 0xA1, 0xA1, 0xAA);

        _leftEye.Background = eyeColor;
        _rightEye.Background = eyeColor;
        _leftShine.Visibility = outfit == "Shades" ? Visibility.Collapsed : Visibility.Visible;
        _rightShine.Visibility = outfit == "Shades" ? Visibility.Collapsed : Visibility.Visible;
        _leftCheek.Opacity = voiceStyle == "nixi" ? 1.0 : (voiceStyle == "operator" ? 0.35 : 0.85);
        _rightCheek.Opacity = _leftCheek.Opacity;
        if (voiceStyle == "operator")
        {
            _leftEye.Height *= 0.85;
            _rightEye.Height *= 0.85;
        }
        else if (voiceStyle == "witty")
        {
            _rightEye.Height *= 0.88;
        }

        var drive = Math.Clamp(level, 0, 1);
        switch (state)
        {
            case HudState.Listening:
                _leftEye.Width = 6.5; _rightEye.Width = 6.5;
                _leftEye.Height = 8.0 + drive * 2.2;
                _rightEye.Height = 8.0 + drive * 2.2;
                _leftEye.CornerRadius = new CornerRadius(3.25);
                _rightEye.CornerRadius = new CornerRadius(3.25);
                _mouth.Width = 5.5 + drive * 4.0;
                _mouth.Height = 2.2 + drive * 2.6;
                _mouth.CornerRadius = new CornerRadius(drive > 0.25 ? 2.0 : 0.5, drive > 0.25 ? 2.0 : 0.5, 2.5, 2.5);
                _tx.X = Math.Sin(phase * 0.08) * 0.8;
                _tx.Y = Math.Sin(phase * 0.12) * 0.6 - drive * 0.8;
                break;
            case HudState.Thinking:
                _leftEye.Width = 6.2; _rightEye.Width = 6.2;
                _leftEye.Height = 7.0 + Math.Max(0, Math.Sin(phase * 0.2) * 1.4);
                _rightEye.Height = 7.0 + Math.Max(0, -Math.Sin(phase * 0.2) * 1.4);
                _leftEye.CornerRadius = new CornerRadius(3.1);
                _rightEye.CornerRadius = new CornerRadius(3.1);
                _mouth.Width = 4.2; _mouth.Height = 2.0;
                _tx.X = Math.Sin(phase * 0.16) * 2.2;
                _tx.Y = -1.0;
                break;
            case HudState.Done:
                _leftEye.Width = 7.0; _rightEye.Width = 7.0;
                _leftEye.Height = 3.2; _rightEye.Height = 3.2;
                _leftEye.CornerRadius = new CornerRadius(2.5, 2.5, 0.5, 0.5);
                _rightEye.CornerRadius = new CornerRadius(2.5, 2.5, 0.5, 0.5);
                _leftShine.Visibility = Visibility.Collapsed;
                _rightShine.Visibility = Visibility.Collapsed;
                _mouth.Width = 8.0; _mouth.Height = 2.8;
                _tx.X = 0; _tx.Y = -0.5;
                break;
            default:
                if (outfit == "Shades")
                {
                    _leftEye.Width = 8.0; _rightEye.Width = 8.0;
                    _leftEye.Height = 4.0; _rightEye.Height = 4.0;
                    _leftEye.CornerRadius = new CornerRadius(1.5);
                    _rightEye.CornerRadius = new CornerRadius(1.5);
                }
                else
                {
                    _leftEye.Width = 6.2; _rightEye.Width = 6.2;
                    _leftEye.Height = 7.8; _rightEye.Height = 7.8;
                    _leftEye.CornerRadius = new CornerRadius(3.1);
                    _rightEye.CornerRadius = new CornerRadius(3.1);
                }
                _mouth.Width = musicPlaying ? 7.2 : 5.8;
                _mouth.Height = 2.2;
                if (musicPlaying)
                {
                    _tx.X = Math.Sin(phase * 0.35) * 1.4;
                    _tx.Y = -Math.Abs(Math.Cos(phase * 0.35)) * 1.4;
                }
                else
                {
                    _tx.X = Math.Sin(phase * 0.06) * 0.4;
                    _tx.Y = Math.Sin(phase * 0.09) * 0.5;
                }
                break;
        }
    }

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
        new(global::Windows.UI.Color.FromArgb(a, r, g, b));
}
