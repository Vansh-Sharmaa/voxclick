using Microsoft.UI.Xaml;

namespace VoxClick.Windows.UI;

/// <summary>
/// Embedded WebView2 window for live 3D lessons and spatial explainers
/// served by <c>explain3d.py</c>, avoiding an external browser tab. Thin window
/// wrapper around <see cref="LessonStagePanel"/>.
/// </summary>
public sealed partial class LessonStageWindow : Window
{
    private static LessonStageWindow? _active;

    private readonly LessonStagePanel _panel;

    private LessonStageWindow(string title)
    {
        UiKit.ConfigureWindow(
            this,
            string.IsNullOrWhiteSpace(title) ? "VoxClick — Live 3D Lesson" : title,
            960,
            660,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        _panel = new LessonStagePanel(title);
        _panel.TitleChanged += t => Title = t;
        UiKit.AddEscapeAccelerator(_panel, Close);
        Content = _panel;

        Closed += (_, _) =>
        {
            if (ReferenceEquals(_active, this)) _active = null;
            _panel.Close();
        };
    }

    public static void ShowOrUpdate(string url, string title = "")
    {
        if (_active == null)
        {
            _active = new LessonStageWindow(title);
        }
        else if (!string.IsNullOrWhiteSpace(title))
        {
            _active._panel.SetTitle(title);
            _active.Title = title;
        }
        _active._panel.LoadUrl(url, title);
        _active.Activate();
    }

    public static void CloseActive()
    {
        try { _active?.Close(); } catch { }
        _active = null;
    }
}
