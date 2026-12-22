using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// The app catalog: open windows (bring to front, restoring a minimized one)
/// and installed apps (open from the Start Menu shortcut). Both lists are read
/// fresh on refresh; nothing here acts on the screen beyond the button you press.
/// </summary>
public sealed partial class AppCatalogWindow : Window
{
    private const int MaxRows = 200;

    private readonly StackPanel _windowsList = new() { Spacing = 6 };
    private readonly StackPanel _appsList = new() { Spacing = 2 };
    private readonly TextBlock _windowsStatus;
    private readonly TextBlock _appsStatus;
    private readonly TextBox _filter;
    private IReadOnlyList<AppCatalog.InstalledApp> _apps = Array.Empty<AppCatalog.InstalledApp>();

    public AppCatalogWindow()
    {
        UiKit.ConfigureWindow(
            this,
            Loc.Get("appcatalog.title"),
            640,
            640,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        _windowsStatus = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        _appsStatus = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        _filter = UiKit.TextInput(Loc.Get("appcatalog.filter"));
        _filter.TextChanged += (_, _) => RenderApps();

        var refresh = SettingsUi.SmallButton(Loc.Get("common.refresh"), Reload, AppIconKind.Refresh);

        var header = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(UiKit.Text(Loc.Get("appcatalog.heading"), UiTextStyle.Title));
        heading.Children.Add(UiKit.Text(
            Loc.Get("appcatalog.subtitle"),
            UiTextStyle.Secondary,
            wrap: true));
        Grid.SetColumn(heading, 0);
        Grid.SetColumn(refresh, 1);
        refresh.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(heading);
        header.Children.Add(refresh);

        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(header);
        content.Children.Add(UiKit.Card(UiKit.Section(
            Loc.Get("appcatalog.windows"), null, _windowsStatus, _windowsList)));
        content.Children.Add(UiKit.Card(UiKit.Section(
            Loc.Get("appcatalog.installed"), null, _filter, _appsStatus, _appsList)));

        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(24, 20, 24, 24),
            Background = UiKit.Brush("AppCanvasBrush"),
        };
        UiKit.ApplyControlResources(scroll);
        Content = scroll;

        Reload();
    }

    private void Reload()
    {
        RenderWindows();
        _apps = AppCatalog.Apps(AppCatalog.ShortcutRoots());
        RenderApps();
    }

    private void RenderWindows()
    {
        _windowsList.Children.Clear();
        IReadOnlyList<WindowFocus.OpenWindow> windows;
        try
        {
            windows = WindowFocus.List();
        }
        catch (Exception exc)
        {
            _windowsStatus.Text = Loc.Get("appcatalog.listError") + exc.Message;
            return;
        }

        _windowsStatus.Text = windows.Count == 0 ? Loc.Get("appcatalog.noWindows") : Loc.Format("appcatalog.openCount", windows.Count);
        foreach (var window in windows.Take(MaxRows))
        {
            var labels = new StackPanel { Spacing = 1 };
            var title = UiKit.Text(window.Title, UiTextStyle.Body);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            labels.Children.Add(title);
            var meta = window.Process + (window.Minimized ? " · " + Loc.Get("appcatalog.minimized") : "");
            labels.Children.Add(UiKit.Text(meta, UiTextStyle.Caption));

            var bring = SettingsUi.SmallButton(
                window.Minimized ? Loc.Get("appcatalog.restore") : Loc.Get("appcatalog.bringFront"),
                () =>
                {
                    if (WindowFocus.Focus(window.Hwnd)) RenderWindows();
                });

            var row = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            Grid.SetColumn(labels, 0);
            Grid.SetColumn(bring, 1);
            bring.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(labels);
            row.Children.Add(bring);
            _windowsList.Children.Add(row);
        }
    }

    private void RenderApps()
    {
        _appsList.Children.Clear();
        var shown = AppCatalog.Filter(_apps, _filter.Text);
        _appsStatus.Text = _apps.Count == 0
            ? Loc.Get("appcatalog.noApps")
            : shown.Count == _apps.Count
                ? Loc.Format("appcatalog.appCount", _apps.Count)
                : Loc.Format("appcatalog.appCountFiltered", shown.Count, _apps.Count);
        foreach (var app in shown.Take(MaxRows))
        {
            var open = SettingsUi.SmallButton(Loc.Get("common.open"), () => AppCatalog.Launch(app));
            open.MinWidth = 64;
            var row = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
            };
            var name = UiKit.Text(app.Name, UiTextStyle.Body);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 0);
            Grid.SetColumn(open, 1);
            row.Children.Add(name);
            row.Children.Add(open);
            _appsList.Children.Add(row);
        }
    }
}
