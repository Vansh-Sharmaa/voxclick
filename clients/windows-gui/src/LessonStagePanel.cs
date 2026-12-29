using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// Reusable WebView2 surface for live 3D lessons and spatial explainers served
/// by <c>explain3d.py</c>. Hosted both by the standalone
/// <see cref="LessonStageWindow"/> and by the split workspace.
/// </summary>
public sealed class LessonStagePanel : UserControl
{
    private readonly WebView2 _webView = new();
    private readonly TextBlock _titleText;
    private string _currentUrl = "";

    /// <summary>Raised when the stage title changes.</summary>
    public event Action<string>? TitleChanged;

    public LessonStagePanel(string? title = null)
    {
        _titleText = UiKit.Text(
            string.IsNullOrWhiteSpace(title) ? "Live 3D Lesson" : title!,
            UiTextStyle.Section);
        _titleText.VerticalAlignment = VerticalAlignment.Center;

        var openExternal = UiKit.SecondaryButton("Open in Browser", OpenInBrowser, AppIconKind.External);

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
        Content = root;
    }

    public string CurrentUrl => _currentUrl;

    public string CurrentTitle => _titleText.Text;

    public void SetTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        _titleText.Text = title!;
        TitleChanged?.Invoke(title!);
    }

    /// <summary>Loads a lesson or explainer URL into the embedded web view.</summary>
    public void LoadUrl(string url, string? title = null)
    {
        if (!string.IsNullOrWhiteSpace(title)) SetTitle(title);
        if (string.IsNullOrWhiteSpace(url)) return;
        _currentUrl = url;
        _ = LoadUrlAsync(url);
    }

    /// <summary>Closes the underlying WebView2 when the hosting window goes away.</summary>
    public void Close()
    {
        try { _webView.Close(); } catch { }
    }

    private async Task LoadUrlAsync(string url)
    {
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

    private void OpenInBrowser()
    {
        if (string.IsNullOrWhiteSpace(_currentUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_currentUrl) { UseShellExecute = true });
        }
        catch { }
    }
}
