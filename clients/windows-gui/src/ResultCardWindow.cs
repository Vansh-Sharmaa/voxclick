using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows.UI;

/// <summary>
/// Renders the structured result card parsed from an agent reply's
/// <c>&lt;ANSWER&gt;</c> / <c>&lt;ARTIFACTS&gt;</c> / <c>&lt;NEXT_ACTIONS&gt;</c>
/// / <c>&lt;WAIT_FOR&gt;</c> blocks (see <c>voxclick.result_protocol</c>).
/// </summary>
public sealed partial class ResultCardWindow : Window
{
    private static ResultCardWindow? _active;

    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly TextBlock _titleText = new();

    private ResultCardWindow()
    {
        UiKit.ConfigureWindow(this, "Result", 560, 620, resizable: true, center: true, mica: false, extendContentIntoTitleBar: false);

        _titleText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _titleText.FontSize = 16;
        _titleText.TextTrimming = TextTrimming.CharacterEllipsis;

        var header = new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 12, 18, 12),
            Child = _titleText,
        };

        var scroll = new ScrollViewer
        {
            Content = _body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(18, 14, 18, 18),
        };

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
        Grid.SetRow(scroll, 1);
        root.Children.Add(header);
        root.Children.Add(scroll);

        UiKit.ApplyControlResources(root);
        UiKit.AddEscapeAccelerator(root, Close);
        Content = root;

        Closed += (_, _) =>
        {
            if (ReferenceEquals(_active, this)) _active = null;
        };
    }

    /// <summary>Shows (or refreshes) the result card window from a `result.card` payload.</summary>
    public static void ShowOrUpdate(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return;
        if (_active == null) _active = new ResultCardWindow();
        _active.Render(data);
        _active.Activate();
    }

    private void Render(JsonElement data)
    {
        var title = Str(data, "title");
        if (string.IsNullOrWhiteSpace(title)) title = "Result";
        _titleText.Text = title;
        Title = title;

        _body.Children.Clear();

        var outcome = Str(data, "outcome");
        if (!string.IsNullOrWhiteSpace(outcome))
        {
            _body.Children.Add(UiKit.Card(
                UiKit.Text(outcome, UiTextStyle.Title, wrap: true),
                padding: 16,
                radius: 12));
        }

        var numbers = Array(data, "numbers");
        if (numbers.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            foreach (var n in numbers)
            {
                var value = Str(n, "value");
                var label = Str(n, "label");
                if (string.IsNullOrWhiteSpace(value)) continue;
                var stack = new StackPanel { Spacing = 1 };
                stack.Children.Add(UiKit.Text(value, UiTextStyle.CardTitle));
                if (!string.IsNullOrWhiteSpace(label)) stack.Children.Add(UiKit.Text(label, UiTextStyle.Meta));
                var was = Str(n, "was");
                if (!string.IsNullOrWhiteSpace(was))
                {
                    stack.Children.Add(UiKit.Text($"was {was}", UiTextStyle.Meta));
                }
                row.Children.Add(UiKit.Card(stack, padding: 12, radius: 10));
            }
            if (row.Children.Count > 0) _body.Children.Add(row);
        }

        var note = Str(data, "note");
        if (!string.IsNullOrWhiteSpace(note))
        {
            _body.Children.Add(UiKit.Card(UiKit.Text(note, UiTextStyle.Secondary, wrap: true), padding: 12, radius: 10));
        }

        var list = Array(data, "list");
        if (list.Length > 0)
        {
            var stack = new StackPanel { Spacing = 6 };
            var index = 0;
            foreach (var item in list)
            {
                index++;
                var text = Str(item, "text");
                if (string.IsNullOrWhiteSpace(text)) continue;
                var detail = Str(item, "detail");
                var row = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = GridLength.Auto },
                    },
                };
                var left = UiKit.Text($"{index}. {text}", UiTextStyle.Body, wrap: true);
                var right = UiKit.Text(detail, UiTextStyle.Meta);
                right.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(left, 0);
                Grid.SetColumn(right, 1);
                row.Children.Add(left);
                row.Children.Add(right);
                stack.Children.Add(row);
            }
            if (stack.Children.Count > 0)
            {
                _body.Children.Add(UiKit.Card(stack, padding: 14, radius: 10));
            }
        }

        var ask = Array(data, "ask");
        if (ask.Length > 0)
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(UiKit.Text("Pick one", UiTextStyle.Meta));
            foreach (var item in ask)
            {
                var answer = Str(item, "answer");
                var detail = Str(item, "detail");
                var text = string.IsNullOrWhiteSpace(detail) ? answer : $"{answer}  ·  {detail}";
                stack.Children.Add(UiKit.Text("• " + text, UiTextStyle.Body, wrap: true));
            }
            _body.Children.Add(UiKit.Card(stack, padding: 14, radius: 10));
        }

        var nextActions = Array(data, "next_actions");
        if (nextActions.Length > 0)
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(UiKit.Text("Next", UiTextStyle.Meta));
            foreach (var item in nextActions)
            {
                var suggestion = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(suggestion)) continue;
                stack.Children.Add(UiKit.Text("→ " + suggestion, UiTextStyle.Body, wrap: true));
            }
            _body.Children.Add(UiKit.Card(stack, padding: 14, radius: 10));
        }

        var artifacts = Array(data, "artifacts");
        if (artifacts.Length > 0)
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(UiKit.Text("Artifacts", UiTextStyle.Meta));
            foreach (var item in artifacts)
            {
                var path = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(path)) continue;
                var button = UiKit.GhostButton(Path.GetFileName(path), () => OpenArtifact(path));
                stack.Children.Add(button);
            }
            _body.Children.Add(UiKit.Card(stack, padding: 14, radius: 10));
        }

        var report = Str(data, "report");
        if (!string.IsNullOrWhiteSpace(report))
        {
            var card = new StackPanel { Spacing = 6 };
            card.Children.Add(UiKit.Text("Full report", UiTextStyle.Meta));
            card.Children.Add(UiKit.Text(report, UiTextStyle.Body, wrap: true));
            _body.Children.Add(UiKit.Card(card, padding: 14, radius: 10));
        }
    }

    private static void OpenArtifact(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
        }
        catch
        {
            // Opening is best-effort; the path stays visible in the card.
        }
    }

    private static JsonElement[] Array(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return System.Array.Empty<JsonElement>();
        var items = new List<JsonElement>();
        foreach (var item in value.EnumerateArray()) items.Add(item);
        return items.ToArray();
    }

    private static string Str(JsonElement row, string name)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty(name, out var v)) return "";
        return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }
}
