using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Freefall.Windows.UI;

public enum AppIconKind
{
    Mark,
    Mic,
    MicOff,
    Waveform,
    Stop,
    Check,
    Alert,
    Info,
    Settings,
    Sliders,
    History,
    Keyboard,
    Shield,
    Screen,
    Monitor,
    Region,
    Image,
    Search,
    Tray,
    Close,
    ChevronLeft,
    ChevronRight,
    ChevronUp,
    ChevronDown,
    Send,
    Pointer,
    Speaker,
    VolumeX,
    Lock,
    Play,
    Pause,
    Trash,
    Plus,
    Minus,
    Copy,
    External,
    Eye,
    EyeOff,
    Sun,
    Moon,
    ArrowUp,
    ArrowDown,
    ArrowLeft,
    ArrowRight,
    Dots,
    Refresh,
    Power,
    Folder,
    Globe,
    Command,
}

/// <summary>
/// VoxClick's monochrome, 24-unit stroke icon set. Every glyph is constructed
/// from geometry at runtime so it inherits the theme foreground and stays
/// crisp at 16-28 px without shipping bitmap variants.
/// </summary>
public static class AppIcons
{
    private const double ViewSize = 24;

    public static FrameworkElement Create(AppIconKind kind, double size = 16, Brush? foreground = null)
    {
        var canvas = new Canvas
        {
            Width = ViewSize,
            Height = ViewSize,
            Background = null,
        };
        var pen = new IconPen(canvas, foreground ?? ThemeManager.Brush("AppTextPrimaryBrush"));
        Draw(pen, kind);

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = canvas,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static void Draw(IconPen p, AppIconKind kind)
    {
        switch (kind)
        {
            case AppIconKind.Mark:
                p.Poly((5.5, 5.5), (12, 18.2), (18.5, 5.5));
                p.Circle(12, 21.1, 1.2, filled: true);
                break;

            case AppIconKind.Mic:
                p.RoundedRect(9, 3, 6, 10.5, 3);
                p.Arc(12, 11.4, 6.5, 7, 0, 180);
                p.Line(12, 18.4, 12, 21);
                p.Line(8.5, 21, 15.5, 21);
                break;

            case AppIconKind.MicOff:
                p.RoundedRect(9, 3, 6, 10.5, 3);
                p.Line(4, 4, 20, 20);
                p.Line(12, 18.4, 12, 21);
                p.Line(8.5, 21, 15.5, 21);
                break;

            case AppIconKind.Waveform:
                p.Line(4, 10, 4, 14);
                p.Line(8, 6.5, 8, 17.5);
                p.Line(12, 3.5, 12, 20.5);
                p.Line(16, 7.5, 16, 16.5);
                p.Line(20, 10, 20, 14);
                break;

            case AppIconKind.Stop:
                p.RoundedRect(7, 7, 10, 10, 2, filled: true);
                break;

            case AppIconKind.Check:
                p.Poly((5, 12.5), (10, 17.5), (19, 7.5));
                break;

            case AppIconKind.Alert:
                p.Closed((12, 3.5), (21, 19), (3, 19));
                p.Line(12, 9, 12, 13.5);
                p.Circle(12, 16.5, 0.9, filled: true);
                break;

            case AppIconKind.Info:
                p.Circle(12, 12, 8.5);
                p.Line(12, 10.5, 12, 16.5);
                p.Circle(12, 7.5, 0.9, filled: true);
                break;

            case AppIconKind.Settings:
                p.Circle(12, 12, 6);
                p.Circle(12, 12, 2.4);
                for (var i = 0; i < 8; i++)
                {
                    var angle = i * Math.PI / 4;
                    p.Line(
                        12 + Math.Cos(angle) * 6,
                        12 + Math.Sin(angle) * 6,
                        12 + Math.Cos(angle) * 8.4,
                        12 + Math.Sin(angle) * 8.4);
                }
                break;

            case AppIconKind.Sliders:
                p.Line(4, 6.5, 20, 6.5);
                p.Line(4, 12, 20, 12);
                p.Line(4, 17.5, 20, 17.5);
                p.Circle(9, 6.5, 2.1, filled: true);
                p.Circle(15.5, 12, 2.1, filled: true);
                p.Circle(8, 17.5, 2.1, filled: true);
                break;

            case AppIconKind.History:
                p.Circle(12, 12, 8);
                p.Poly((12, 7), (12, 12), (16, 14.5));
                break;

            case AppIconKind.Keyboard:
                p.RoundedRect(3, 6, 18, 12, 2.5);
                foreach (var x in new[] { 7.0, 10.5, 14.0, 17.0 })
                {
                    p.Circle(x, 9.5, 0.75, filled: true);
                    p.Circle(x, 12.5, 0.75, filled: true);
                }
                p.Line(7.5, 15.5, 16.5, 15.5);
                break;

            case AppIconKind.Shield:
                p.Closed((12, 3), (19, 6), (19, 11.5), (16.5, 16.5), (12, 20.5), (7.5, 16.5), (5, 11.5), (5, 6));
                p.Poly((9, 11.5), (11.5, 14), (15.5, 9.5));
                break;

            case AppIconKind.Screen:
                p.RoundedRect(3, 4.5, 18, 12.5, 2);
                p.Line(8, 20, 16, 20);
                p.Line(12, 17, 12, 20);
                break;

            case AppIconKind.Monitor:
                p.RoundedRect(2.5, 4, 19, 12, 2);
                p.Line(9, 20, 15, 20);
                p.Line(12, 16, 12, 20);
                break;

            case AppIconKind.Region:
                p.Poly((8, 4), (4, 4), (4, 8));
                p.Poly((16, 4), (20, 4), (20, 8));
                p.Poly((20, 16), (20, 20), (16, 20));
                p.Poly((8, 20), (4, 20), (4, 16));
                p.Circle(12, 12, 1.1, filled: true);
                break;

            case AppIconKind.Image:
                p.RoundedRect(3, 5, 18, 14, 2);
                p.Circle(8.5, 10, 1.5);
                p.Poly((4.5, 17), (10, 12), (14, 15), (17, 12), (20, 16));
                break;

            case AppIconKind.Search:
                p.Circle(10.5, 10.5, 6);
                p.Line(15, 15, 20.5, 20.5);
                break;

            case AppIconKind.Tray:
                p.Line(12, 4, 12, 14.5);
                p.Poly((8, 10.5), (12, 14.5), (16, 10.5));
                p.Poly((4, 16), (4, 20), (20, 20), (20, 16));
                break;

            case AppIconKind.Close:
                p.Line(6, 6, 18, 18);
                p.Line(18, 6, 6, 18);
                break;

            case AppIconKind.ChevronLeft:
                p.Poly((15, 5), (8, 12), (15, 19));
                break;

            case AppIconKind.ChevronRight:
                p.Poly((9, 5), (16, 12), (9, 19));
                break;

            case AppIconKind.ChevronUp:
                p.Poly((5, 15), (12, 8), (19, 15));
                break;

            case AppIconKind.ChevronDown:
                p.Poly((5, 9), (12, 16), (19, 9));
                break;

            case AppIconKind.Send:
                p.Closed((21, 3), (14, 21), (11, 13), (3, 10));
                p.Line(21, 3, 11, 13);
                break;

            case AppIconKind.Pointer:
                p.Closed((6, 3.5), (18, 12.5), (12.6, 13.6), (15.5, 20.2), (13, 21.3), (10.1, 14.7), (6, 18.6));
                break;

            case AppIconKind.Speaker:
                p.Closed((4, 9.5), (8, 9.5), (13, 5), (13, 19), (8, 14.5), (4, 14.5));
                p.Arc(13, 12, 4, 4, -50, 100);
                p.Arc(13, 12, 7, 7, -50, 100);
                break;

            case AppIconKind.VolumeX:
                p.Closed((4, 9.5), (8, 9.5), (13, 5), (13, 19), (8, 14.5), (4, 14.5));
                p.Line(16.5, 9.5, 21, 14.5);
                p.Line(21, 9.5, 16.5, 14.5);
                break;

            case AppIconKind.Lock:
                p.RoundedRect(5, 10.5, 14, 10, 2);
                p.Arc(12, 10.5, 4, 4, 180, 180);
                p.Circle(12, 15.5, 1.2, filled: true);
                break;

            case AppIconKind.Play:
                p.Closed((8, 5), (19, 12), (8, 19));
                break;

            case AppIconKind.Pause:
                p.RoundedRect(8, 5, 3, 14, 1.2, filled: true);
                p.RoundedRect(13, 5, 3, 14, 1.2, filled: true);
                break;

            case AppIconKind.Trash:
                p.Line(4, 7, 20, 7);
                p.Poly((9, 7), (9, 4.5), (15, 4.5), (15, 7));
                p.Poly((6, 7), (7, 20), (17, 20), (18, 7));
                p.Line(10, 11, 10, 16);
                p.Line(14, 11, 14, 16);
                break;

            case AppIconKind.Plus:
                p.Line(12, 5, 12, 19);
                p.Line(5, 12, 19, 12);
                break;

            case AppIconKind.Minus:
                p.Line(5, 12, 19, 12);
                break;

            case AppIconKind.Copy:
                p.RoundedRect(4, 4, 12, 12, 2);
                p.RoundedRect(8, 8, 12, 12, 2);
                break;

            case AppIconKind.External:
                p.Poly((13, 5), (19, 5), (19, 11));
                p.Line(10, 14, 19, 5);
                p.Poly((11, 6), (5, 6), (5, 19), (18, 19), (18, 13));
                break;

            case AppIconKind.Eye:
                p.Arc(12, 12, 9, 6, 180, 180);
                p.Arc(12, 12, 9, 6, 0, 180);
                p.Circle(12, 12, 2.5);
                break;

            case AppIconKind.EyeOff:
                p.Arc(12, 12, 9, 6, 180, 180);
                p.Circle(12, 12, 2.5);
                p.Line(4, 4, 20, 20);
                break;

            case AppIconKind.Sun:
                p.Circle(12, 12, 4);
                for (var i = 0; i < 8; i++)
                {
                    var angle = i * Math.PI / 4;
                    p.Line(
                        12 + Math.Cos(angle) * 6.5,
                        12 + Math.Sin(angle) * 6.5,
                        12 + Math.Cos(angle) * 9.2,
                        12 + Math.Sin(angle) * 9.2);
                }
                break;

            case AppIconKind.Moon:
                p.BezierPath(
                    closed: true,
                    (15, 4.5, 8.5, 4.5, 3.5, 7.8, 3.5, 12),
                    (3.5, 12, 3.5, 16.2, 8.5, 19.5, 15, 19.5),
                    (15, 19.5, 10.5, 17.8, 7, 15.2, 7, 12),
                    (7, 12, 7, 8.8, 10.5, 6.2, 15, 4.5));
                break;

            case AppIconKind.ArrowUp:
                p.Line(12, 19, 12, 5);
                p.Poly((6.5, 10.5), (12, 5), (17.5, 10.5));
                break;

            case AppIconKind.ArrowDown:
                p.Line(12, 5, 12, 19);
                p.Poly((6.5, 13.5), (12, 19), (17.5, 13.5));
                break;

            case AppIconKind.ArrowLeft:
                p.Line(19, 12, 5, 12);
                p.Poly((10.5, 6.5), (5, 12), (10.5, 17.5));
                break;

            case AppIconKind.ArrowRight:
                p.Line(5, 12, 19, 12);
                p.Poly((13.5, 6.5), (19, 12), (13.5, 17.5));
                break;

            case AppIconKind.Dots:
                p.Circle(6, 12, 1.4, filled: true);
                p.Circle(12, 12, 1.4, filled: true);
                p.Circle(18, 12, 1.4, filled: true);
                break;

            case AppIconKind.Refresh:
                p.Arc(12, 12, 7.5, 7.5, -50, 290);
                p.Poly((14, 3.5), (18, 4.5), (17, 8.5));
                break;

            case AppIconKind.Power:
                p.Arc(12, 12, 7.5, 7.5, -55, 290);
                p.Line(12, 3, 12, 12);
                break;

            case AppIconKind.Folder:
                p.Closed((3, 19), (3, 5.5), (9.5, 5.5), (12, 8), (21, 8), (21, 19));
                break;

            case AppIconKind.Globe:
                p.Circle(12, 12, 8.5);
                p.EllipseOutline(12, 12, 4, 8.5);
                p.Line(3.5, 12, 20.5, 12);
                break;

            case AppIconKind.Command:
                p.Poly((7, 8), (12, 12), (7, 16));
                p.Line(13, 16, 18, 16);
                break;

            default:
                p.Circle(12, 12, 2, filled: true);
                break;
        }
    }

    private sealed class IconPen
    {
        private readonly Canvas _canvas;
        private readonly Brush _brush;

        public IconPen(Canvas canvas, Brush brush)
        {
            _canvas = canvas;
            _brush = brush;
        }

        public void Line(double x1, double y1, double x2, double y2)
        {
            Poly((x1, y1), (x2, y2));
        }

        public void Poly(params (double X, double Y)[] points)
        {
            AddPolyline(points, closed: false, filled: false);
        }

        public void Closed(params (double X, double Y)[] points)
        {
            AddPolyline(points, closed: true, filled: false);
        }

        public void Circle(double cx, double cy, double r, bool filled = false)
        {
            var ellipse = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Stroke = _brush,
                StrokeThickness = filled ? 0 : UiTokens.IconStroke,
                Fill = filled ? _brush : null,
            };
            Canvas.SetLeft(ellipse, cx - r);
            Canvas.SetTop(ellipse, cy - r);
            _canvas.Children.Add(ellipse);
        }

        public void EllipseOutline(double cx, double cy, double rx, double ry)
        {
            var ellipse = new Ellipse
            {
                Width = rx * 2,
                Height = ry * 2,
                Stroke = _brush,
                StrokeThickness = UiTokens.IconStroke,
                Fill = null,
            };
            Canvas.SetLeft(ellipse, cx - rx);
            Canvas.SetTop(ellipse, cy - ry);
            _canvas.Children.Add(ellipse);
        }

        public void RoundedRect(double x, double y, double width, double height, double radius, bool filled = false)
        {
            var border = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(radius),
                BorderBrush = _brush,
                BorderThickness = filled ? new Thickness(0) : new Thickness(UiTokens.IconStroke),
                Background = filled ? _brush : null,
            };
            Canvas.SetLeft(border, x);
            Canvas.SetTop(border, y);
            _canvas.Children.Add(border);
        }

        public void Arc(double cx, double cy, double rx, double ry, double startDegrees, double sweepDegrees)
        {
            var start = PointOn(cx, cy, rx, ry, startDegrees);
            var end = PointOn(cx, cy, rx, ry, startDegrees + sweepDegrees);
            var figure = new PathFigure
            {
                StartPoint = start,
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new ArcSegment
            {
                Point = end,
                Size = new Size(rx, ry),
                SweepDirection = sweepDegrees >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                IsLargeArc = Math.Abs(sweepDegrees) > 180,
            });
            AddPath(figure, filled: false);
        }

        public void BezierPath(bool closed, params (double X0, double Y0, double C1X, double C1Y, double C2X, double C2Y, double X1, double Y1)[] curves)
        {
            if (curves.Length == 0) return;

            var figure = new PathFigure
            {
                StartPoint = new Point(curves[0].X0, curves[0].Y0),
                IsClosed = closed,
                IsFilled = false,
            };
            foreach (var curve in curves)
            {
                figure.Segments.Add(new BezierSegment
                {
                    Point1 = new Point(curve.C1X, curve.C1Y),
                    Point2 = new Point(curve.C2X, curve.C2Y),
                    Point3 = new Point(curve.X1, curve.Y1),
                });
            }

            AddPath(figure, filled: false);
        }

        private void AddPolyline((double X, double Y)[] points, bool closed, bool filled)
        {
            if (points.Length == 0) return;
            var figure = new PathFigure
            {
                StartPoint = new Point(points[0].X, points[0].Y),
                IsClosed = closed,
                IsFilled = filled,
            };
            var segment = new PolyLineSegment();
            for (var i = 1; i < points.Length; i++)
            {
                segment.Points.Add(new Point(points[i].X, points[i].Y));
            }
            figure.Segments.Add(segment);
            AddPath(figure, filled);
        }

        private void AddPath(PathFigure figure, bool filled)
        {
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            _canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry,
                Stroke = _brush,
                StrokeThickness = UiTokens.IconStroke,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = filled ? _brush : null,
            });
        }

        private static Point PointOn(double cx, double cy, double rx, double ry, double degrees)
        {
            var radians = degrees * Math.PI / 180.0;
            return new Point(cx + Math.Cos(radians) * rx, cy + Math.Sin(radians) * ry);
        }
    }
}
