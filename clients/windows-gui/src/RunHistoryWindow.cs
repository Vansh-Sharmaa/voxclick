using System;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VoxClick.Windows.UI;

/// <summary>Recent runs with their per-step timings and outcomes.</summary>
public sealed partial class RunHistoryWindow : Window
{
    private readonly AppState _state;
    private readonly StackPanel _list = new() { Spacing = 10 };
    private PropertyChangedEventHandler? _handler;

    public RunHistoryWindow(AppState state)
    {
        _state = state;
        UiKit.ConfigureWindow(
            this,
            Loc.Get("runhistory.title"),
            700,
            600,
            resizable: true,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        var clear = SettingsUi.SmallButton(Loc.Get("runhistory.clear"), Clear, AppIconKind.Trash);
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
        heading.Children.Add(UiKit.Text(Loc.Get("runhistory.heading"), UiTextStyle.Title));
        heading.Children.Add(UiKit.Text(
            Loc.Get("runhistory.subtitle"),
            UiTextStyle.Secondary,
            wrap: true));
        Grid.SetColumn(heading, 0);
        Grid.SetColumn(clear, 1);
        clear.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(heading);
        top.Children.Add(clear);

        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(top);
        content.Children.Add(_list);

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

        _handler = (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.RunHistory))
            {
                DispatcherQueue.TryEnqueue(Rebuild);
            }
        };
        _state.PropertyChanged += _handler;
        Closed += (_, _) =>
        {
            if (_handler != null)
            {
                _state.PropertyChanged -= _handler;
                _handler = null;
            }
        };
        Rebuild();
    }

    private void Clear()
    {
        _state.ClearRunHistory();
        Rebuild();
    }

    public void Rebuild()
    {
        _list.Children.Clear();
        var runs = _state.RunHistory;
        if (runs.Count == 0)
        {
            _list.Children.Add(UiKit.Text(Loc.Get("runhistory.empty"), UiTextStyle.Secondary, wrap: true));
            return;
        }

        foreach (var run in runs.Take(RunHistoryStore.MaxRuns))
        {
            _list.Children.Add(BuildRunCard(run));
        }
    }

    private FrameworkElement BuildRunCard(RunTrace run)
    {
        var stack = new StackPanel { Spacing = 8 };

        var statusGlyph = run.State switch
        {
            "failed" => AppIcons.Create(AppIconKind.Alert, 16, StepVisuals.BrushFor("#EF4444")),
            "running" => AppIcons.Create(AppIconKind.Refresh, 16, UiKit.Brush("AppAccentBrush")),
            _ => AppIcons.Create(AppIconKind.Check, 16, StepVisuals.BrushFor("#10B981")),
        };
        var title = UiKit.Text(run.Title, UiTextStyle.BodyStrong);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var meta = UiKit.Text($"{run.State} · {run.When} · {run.DurationSeconds:F1}s", UiTextStyle.Caption);
        var labels = new StackPanel { Spacing = 2, Children = { title, meta } };
        var header = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        statusGlyph.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(statusGlyph, 0);
        Grid.SetColumn(labels, 1);
        header.Children.Add(statusGlyph);
        header.Children.Add(labels);
        stack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(run.Summary))
        {
            var summary = UiKit.Text(run.Summary, UiTextStyle.Meta, wrap: true);
            summary.Opacity = 0.8;
            stack.Children.Add(summary);
        }

        if (run.Steps.Count == 0)
        {
            stack.Children.Add(UiKit.Text(Loc.Get("runhistory.noSteps"), UiTextStyle.Caption));
        }
        else
        {
            foreach (var step in run.Steps.Take(20))
            {
                stack.Children.Add(BuildTraceRow(step));
            }
        }

        stack.Children.Add(BuildCorrection());

        return new Border
        {
            Background = UiKit.Brush("AppSurfaceBrush"),
            BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(14, 12, 14, 12),
            Child = stack,
        };
    }

    /// <summary>
    /// "Correct this": what should have happened instead becomes a lasting
    /// preference fact in the brain's memory (control op memory_correct), so
    /// the next plan reads it. It never acts on the screen.
    /// </summary>
    private FrameworkElement BuildCorrection()
    {
        var box = new TextBox
        {
            PlaceholderText = Loc.Get("runhistory.placeholder"),
            MinHeight = 32,
        };
        var status = UiKit.Text("", UiTextStyle.Caption, wrap: true);
        Button save = null!;
        save = SettingsUi.SmallButton(Loc.Get("runhistory.correct"), async () =>
        {
            var text = box.Text.Trim();
            if (text.Length == 0)
            {
                status.Text = Loc.Get("runhistory.needText");
                return;
            }

            save.IsEnabled = false;
            status.Text = Loc.Get("runhistory.saving");
            try
            {
                var reply = await BrainControl.CallAsync(_state.BrainUrl, "memory_correct", new { text });
                if (reply.Ok)
                {
                    box.Text = "";
                    status.Text = Loc.Get("runhistory.saved");
                }
                else
                {
                    status.Text = reply.Error ?? Loc.Get("runhistory.notSaved");
                }
            }
            finally
            {
                save.IsEnabled = true;
            }
        }, AppIconKind.Mark);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { box, save },
        };
        box.Width = 380;
        return new StackPanel { Spacing = 6, Children = { row, status } };
    }

    private static FrameworkElement BuildTraceRow(StepRecord step)
    {
        var visual = StepVisuals.For(step.AppName, step.Via, step.Worker);
        var glyph = step.Status switch
        {
            "failed" => AppIcons.Create(AppIconKind.Alert, 15, StepVisuals.BrushFor("#EF4444")),
            "running" => AppIcons.Create(AppIconKind.Refresh, 15, UiKit.Brush("AppAccentBrush")),
            _ => AppIcons.Create(AppIconKind.Check, 15, StepVisuals.BrushFor("#10B981")),
        };

        var heading = UiKit.Text(step.Text, UiTextStyle.Body);
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        var parts = new System.Collections.Generic.List<string>();
        if (!string.IsNullOrWhiteSpace(visual.AccentHex))
        {
            var appLabel = StepVisuals.AppLabel(step.AppName);
            if (appLabel.Length > 0) parts.Add(appLabel);
        }
        if (!string.IsNullOrWhiteSpace(step.Worker)) parts.Add(step.Worker);
        if (step.Parallel && !string.IsNullOrWhiteSpace(step.Lane)) parts.Add("lane " + step.Lane);
        var timing = StepVisuals.Duration(step.DurationMs ?? (step.TotalMs > 0 ? step.TotalMs : null));
        if (timing.Length > 0) parts.Add(timing);
        if (!string.IsNullOrWhiteSpace(step.Error)) parts.Add(step.Error);
        if (!string.IsNullOrWhiteSpace(step.Line) && step.Line != step.Text)
        {
            parts.Add(step.Line.Length > 70 ? step.Line[..70] + "…" : step.Line);
        }
        var detail = UiKit.Text(string.Join(" · ", parts), UiTextStyle.Caption);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var labels = new StackPanel { Spacing = 1, Children = { heading, detail } };
        if (!string.IsNullOrWhiteSpace(step.Saw))
        {
            labels.Children.Add(ExplainLine(Loc.Get("runhistory.saw"), step.Saw));
        }
        if (!string.IsNullOrWhiteSpace(step.Did))
        {
            labels.Children.Add(ExplainLine(Loc.Get("runhistory.did"), step.Did));
        }

        var row = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        glyph.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(glyph, 0);
        Grid.SetColumn(labels, 1);
        row.Children.Add(glyph);
        row.Children.Add(labels);
        return row;
    }

    private static TextBlock ExplainLine(string label, string value)
    {
        var text = UiKit.Text($"{label}: {value}", UiTextStyle.Caption, wrap: true);
        text.Opacity = 0.82;
        return text;
    }
}
