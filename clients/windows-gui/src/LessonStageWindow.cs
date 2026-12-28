using System;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// Embedded WebView2 window for live 3D lessons and spatial explainers
/// served by <c>explain3d.py</c>, avoiding an external browser tab.
/// </summary>
public sealed partial class LessonStageWindow : Window
{
    private static LessonStageWindow? _active;

    private readonly WebView2 _webView = new();
    private readonly TextBlock _titleText;
    private string _currentUrl = "";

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

        _titleText = UiKit.Text(
            string.IsNullOrWhiteSpace(title) ? "Live 3D Lesson" : title,
            UiTextStyle.Section);
        _titleText.VerticalAlignment = VerticalAlignment.Center;

        var openExternal = UiKit.SecondaryButton("Open in Browser", () =>
        {
            if (string.IsNullOrWhiteSpace(_currentUrl)) return;
            try
            {
                Process.Start(new ProcessStartInfo(_currentUrl) { UseShellExecute = true });
            }
            catch { }
        }, AppIconKind.External);

        var header = new Grid
        {
            Padding = new Thickness(16, 10, 16, 10),
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        Grid.SetColumn(_titleText, 0);
        Grid.SetColumn(openExternal, 1);
        header.Children.Add(_titleText);
        header.Children.Add(openExternal);

        var root = new Grid
        {
            Background = UiKit.Brush("AppCanvasBrush"),
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
            },
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(_webView, 1);
        root.Children.Add(header);
        root.Children.Add(_webView);

        UiKit.ApplyControlResources(root);
        UiKit.AddEscapeAccelerator(root, Close);
        Content = root;

        Closed += (_, _) =>
        {
            if (ReferenceEquals(_active, this)) _active = null;
            try { _webView.Close(); } catch { }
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
            _active._titleText.Text = title;
            _active.Title = title;
        }
        _active.LoadUrl(url);
        _active.Activate();
    }

    public static void CloseActive()
    {
        try { _active?.Close(); } catch { }
        _active = null;
    }

    private async void LoadUrl(string url)
    {
        _currentUrl = url;
        try
        {
            await _webView.EnsureCoreWebView2Async();
            _webView.Source = new Uri(url);
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }
    }
}
