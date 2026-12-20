using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// Settings page for personal voice commands: bind spoken phrases to a
/// sequence of local steps (open apps, run a script, focus a window, ...).
/// </summary>
public sealed class PersonalCommandsSettingsPage : Page
{
    private readonly PersonalCommandStore _store;
    private string? _editingId;
    private TextBox _nameBox = null!;
    private TextBox _phrasesBox = null!;
    private TextBox _stepsBox = null!;
    private TextBlock _status = null!;
    private StackPanel _list = null!;

    public PersonalCommandsSettingsPage(PersonalCommandStore store)
    {
        _store = store;
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        _nameBox = UiKit.TextInput("Name (e.g. Start work setup)");
        _phrasesBox = UiKit.TextInput(
            "Phrases, one per line (e.g. start my work setup)",
            multiline: true,
            minHeight: 72);
        _stepsBox = UiKit.TextInput(
            "One step per line:\nopen brave\nopen code\nfocus code\nshell Get-Date\nsay Ready\nkey ctrl+s\ntype hello\nwait 500",
            multiline: true,
            minHeight: 124);
        _stepsBox.Height = 140;
        _phrasesBox.Height = 84;

        _status = UiKit.Text("", UiTextStyle.Caption, wrap: true);

        var saveButton = UiKit.PrimaryButton(Loc.Get("personalcommands.save"), () => SaveCommand());
        var clearButton = UiKit.SecondaryButton(Loc.Get("personalcommands.clear"), () => ClearEditor());

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiTokens.Space2 };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(clearButton);

        var editorCard = SettingsUi.Card(
            "Add or edit a command",
            null,
            UiKit.Field("Name", _nameBox),
            UiKit.Field("Spoken phrases (one per line)", _phrasesBox),
            UiKit.Field("Steps (one per line: open, shell, focus, key, type, say, wait)", _stepsBox),
            buttons,
            _status);

        _list = new StackPanel { Spacing = 8 };
        var listCard = SettingsUi.Card("Saved commands", null, _list);

        Content = SettingsUi.Page(
            "Personal Voice Commands",
            "Bind a spoken phrase (e.g. \"start my work setup\") to a multi-app launch or a script. Phrases run locally in under 15 ms with no model call.",
            editorCard,
            listCard);

        RefreshList();
    }

    private void SetStatus(string text, bool warning = false)
    {
        _status.Text = text;
        _status.Foreground = UiKit.Brush(warning ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");
        _status.FontWeight = warning
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void RefreshList()
    {
        _list.Children.Clear();
        if (_store.Commands.Count == 0)
        {
            _list.Children.Add(UiKit.Text("No personal commands yet. Add one above.", UiTextStyle.Secondary, wrap: true));
            return;
        }

        foreach (var command in _store.Commands)
        {
            var card = new Grid
            {
                ColumnSpacing = UiTokens.Space3,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto }
                }
            };

            var info = new StackPanel { Spacing = 3 };
            info.Children.Add(UiKit.Text(command.Name, UiTextStyle.BodyStrong, wrap: true));
            info.Children.Add(UiKit.Text("Phrases: " + string.Join(", ", command.Phrases), UiTextStyle.Caption, wrap: true));
            info.Children.Add(UiKit.Text(
                "Steps: " + string.Join(" → ", command.Steps.Select(PersonalCommandStore.FormatStep)),
                UiTextStyle.Caption,
                wrap: true));
            Grid.SetColumn(info, 0);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var current = command;
            var edit = SettingsUi.SmallButton("Edit");
            edit.Click += (_, _) => LoadEditor(current);
            var delete = SettingsUi.SmallButton("Delete", null, AppIconKind.Trash);
            delete.Click += (_, _) =>
            {
                _store.Remove(current.Id);
                if (string.Equals(_editingId, current.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ClearEditor();
                }
                RefreshList();
            };
            actions.Children.Add(edit);
            actions.Children.Add(delete);
            Grid.SetColumn(actions, 1);

            card.Children.Add(info);
            card.Children.Add(actions);

            _list.Children.Add(new Border
            {
                Background = UiKit.Brush("AppSurfaceSunkenBrush"),
                BorderBrush = UiKit.Brush("AppBorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
                Padding = new Thickness(12, 10, 12, 10),
                Child = card,
            });
        }
    }

    private void LoadEditor(PersonalCommand command)
    {
        _editingId = command.Id;
        _nameBox.Text = command.Name;
        _phrasesBox.Text = string.Join("\n", command.Phrases);
        _stepsBox.Text = string.Join("\n", command.Steps.Select(PersonalCommandStore.FormatStep));
        SetStatus($"Editing \"{command.Name}\".");
    }

    private void ClearEditor(bool keepStatus = false)
    {
        _editingId = null;
        _nameBox.Text = "";
        _phrasesBox.Text = "";
        _stepsBox.Text = "";
        if (!keepStatus) SetStatus("");
    }

    private void SaveCommand()
    {
        var phrases = _phrasesBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        var steps = new List<PersonalCommandStep>();
        var badLines = new List<string>();
        foreach (var line in _stepsBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parsed = PersonalCommandStore.ParseStepLine(line);
            if (parsed == null) badLines.Add(line.Trim());
            else steps.Add(parsed);
        }

        if (phrases.Count == 0)
        {
            SetStatus("Add at least one spoken phrase.", warning: true);
            return;
        }
        if (steps.Count == 0)
        {
            SetStatus("Add at least one valid step.", warning: true);
            return;
        }
        if (badLines.Count > 0)
        {
            SetStatus($"Unknown step: \"{badLines[0]}\". Use open, shell, focus, key, type, say or wait.", warning: true);
            return;
        }

        var saved = _store.AddOrUpdate(new PersonalCommand
        {
            Id = _editingId ?? Guid.NewGuid().ToString("N"),
            Name = _nameBox.Text.Trim(),
            Phrases = phrases,
            Steps = steps,
        });
        if (saved == null)
        {
            SetStatus("Could not save that command (check the limits).", warning: true);
            return;
        }

        ClearEditor(keepStatus: true);
        SetStatus($"Saved \"{saved.Name}\".");
        RefreshList();
    }
}
