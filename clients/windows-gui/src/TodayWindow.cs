using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// What is due, owed, unfinished and recent, from the brain's own
/// Today snapshot (<c>today.py</c>) over the local control channel. Read-only:
/// this window never claims, recurs or completes anything.
/// </summary>
public sealed partial class TodayWindow : Window
{
    private readonly AppState _state;
    private readonly StackPanel _body = new() { Spacing = 18 };
    private readonly TextBlock _status;
    private readonly Button _refresh;

    public TodayWindow(AppState state)
    {
        _state = state;
        UiKit.ConfigureWindow(
            this,
            Loc.Get("today.title"),
            640,
            640,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        _refresh = SettingsUi.SmallButton(Loc.Get("today.refresh"), Refresh, AppIconKind.Refresh);
        _status = UiKit.Text(Loc.Get("today.loading"), UiTextStyle.Secondary, wrap: true);

        var top = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(UiKit.Text(Loc.Get("today.heading"), UiTextStyle.Title));
        heading.Children.Add(UiKit.Text(
            Loc.Get("today.subtitle"),
            UiTextStyle.Secondary,
            wrap: true));
        Grid.SetColumn(heading, 0);
        Grid.SetColumn(_refresh, 1);
        _refresh.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(heading);
        top.Children.Add(_refresh);

        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(top);
        content.Children.Add(_body);

        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(24, 20, 24, 24),
            Background = UiKit.Brush("AppCanvasBrush"),
        };
        UiKit.ApplyControlResources(scroll);
        UiKit.AddEscapeAccelerator(scroll, Close);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            _status,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Content = scroll;

        _ = RefreshAsync();
    }

    private void Refresh() => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        _refresh.IsEnabled = false;
        _status.Text = Loc.Get("today.asking");
        try
        {
            var reply = await BrainControl.CallAsync(_state.BrainUrl, "today");
            if (!reply.Ok)
            {
                _status.Text = reply.Error ?? Loc.Get("today.noBrain");
                _body.Children.Clear();
                return;
            }

            Render(reply.Value);
        }
        finally
        {
            _refresh.IsEnabled = true;
        }
    }

    private static JsonElement[] Array(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return System.Array.Empty<JsonElement>();
        }

        var rows = new JsonElement[value.GetArrayLength()];
        var i = 0;
        foreach (var row in value.EnumerateArray())
        {
            rows[i++] = row;
        }

        return rows;
    }

    private static string Str(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    private static long? Num(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt64()
            : null;

    private void Render(JsonElement root)
    {
        _body.Children.Clear();
        var now = Num(root, "now");
        _status.Text = now is { } ticks
            ? Loc.Format("today.asOf", DateTimeOffset.FromUnixTimeSeconds(ticks).LocalDateTime.ToString("h:mm tt"))
            : "";

        var due = Array(root, "due");
        var dueStack = new StackPanel { Spacing = 6 };
        if (due.Length == 0)
        {
            dueStack.Children.Add(UiKit.Text(Loc.Get("today.nothingDue"), UiTextStyle.Secondary, wrap: true));
        }

        foreach (var row in due)
        {
            var repeat = Str(row, "repeat") is { Length: > 0 } r ? $" · {r}" : "";
            var kind = Str(row, "kind") is { Length: > 0 } k and not "reminder" ? $" [{k}]" : "";
            var id = Num(row, "id");
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = (id is { } n ? $"#{n}  " : "") + Str(row, "when") + "  ",
                Foreground = UiKit.Brush("AppTextSecondaryBrush"),
            });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Str(row, "text") + kind + repeat });
            dueStack.Children.Add(line);
        }

        var commitments = Array(root, "commitments");
        var commitmentStack = new StackPanel { Spacing = 6 };
        if (commitments.Length == 0)
        {
            commitmentStack.Children.Add(UiKit.Text(Loc.Get("today.noCommitments"), UiTextStyle.Secondary, wrap: true));
        }

        foreach (var row in commitments)
        {
            commitmentStack.Children.Add(UiKit.Text("• " + Str(row, "content"), UiTextStyle.Body, wrap: true));
        }

        var recovery = Array(root, "recovery");
        var recoveryStack = new StackPanel { Spacing = 6 };
        if (recovery.Length == 0)
        {
            recoveryStack.Children.Add(UiKit.Text(Loc.Get("today.noRecovery"), UiTextStyle.Secondary, wrap: true));
        }

        foreach (var row in recovery)
        {
            recoveryStack.Children.Add(UiKit.Text("• " + Str(row, "summary"), UiTextStyle.Body, wrap: true));
        }

        var recent = Array(root, "recent");
        var recentStack = new StackPanel { Spacing = 6 };
        if (recent.Length == 0)
        {
            recentStack.Children.Add(UiKit.Text(Loc.Get("today.noTurns"), UiTextStyle.Secondary, wrap: true));
        }

        foreach (var row in recent)
        {
            var ms = Num(row, "ms");
            var timing = ms is { } t ? $"  {t / 1000.0:0.00}s" : "";
            var route = Str(row, "route") is { Length: > 0 } rt ? $" ({rt})" : "";
            recentStack.Children.Add(UiKit.Text(
                $"#{Str(row, "task_id")}  {Str(row, "heard")} → {Str(row, "status")}{route}{timing}",
                UiTextStyle.Secondary,
                wrap: true));
        }

        _body.Children.Add(UiKit.Card(
            UiKit.Section(Loc.Format("today.due", due.Length), null, dueStack)));
        _body.Children.Add(UiKit.Card(
            UiKit.Section(Loc.Format("today.commitments", commitments.Length), null, commitmentStack)));
        _body.Children.Add(UiKit.Card(
            UiKit.Section(Loc.Format("today.recovery", recovery.Length), null, recoveryStack)));
        _body.Children.Add(UiKit.Card(
            UiKit.Section(Loc.Format("today.recent", recent.Length), null, recentStack)));
    }
}
