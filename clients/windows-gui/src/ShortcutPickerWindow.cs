using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace VoxClick.Windows.UI;

/// <summary>
/// Captures a key combination for one of the global shortcuts (Talk, Open,
/// Stop) and writes it back to AppState. The Change buttons on the onboarding
/// Shortcuts page and Settings > Shortcuts both open this window.
/// </summary>
public sealed partial class ShortcutPickerWindow : Window
{
    private const int WindowWidthDip = 440;
    private const int WindowHeightDip = 360;

    private readonly AppState _state;
    private readonly string _propertyName;
    private readonly bool _allowNone;
    private readonly Action? _onChanged;

    private readonly Button _captureButton;
    private readonly TextBlock _captureText;
    private readonly TextBlock _hintText;
    private readonly Button _clearButton;
    private readonly Button _saveButton;

    private Shortcut? _captured;
    private bool _hasCapture;

    public ShortcutPickerWindow(AppState state, string propertyName, string label, Action? onChanged = null)
    {
        _state = state;
        _propertyName = propertyName;
        _allowNone = propertyName == "Stop";
        _onChanged = onChanged;

        UiKit.ConfigureWindow(
            this,
            "Change shortcut",
            WindowWidthDip,
            WindowHeightDip,
            resizable: false,
            center: true,
            mica: false,
            extendContentIntoTitleBar: false);

        _captureText = new TextBlock
        {
            Text = "Press your shortcut",
            FontSize = UiTokens.FontTitle,
            FontFamily = new FontFamily(UiTokens.FontMonoFamily),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = UiKit.Brush("AppTextPrimaryBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };

        _captureButton = new Button
        {
            Content = _captureText,
            Height = 68,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
            Padding = new Thickness(12, 8, 12, 8),
        };
        UiKit.ApplyButtonVisuals(_captureButton, UiButtonKind.Secondary);
        var captureResources = _captureButton.Resources;
        captureResources["ButtonBackground"] = UiKit.Brush("AppSurfaceSunkenBrush");
        captureResources["ButtonBackgroundPointerOver"] = UiKit.Brush("AppSurfaceRaisedBrush");
        captureResources["ButtonBackgroundPressed"] = UiKit.Brush("AppSurfaceRaisedBrush");
        captureResources["ButtonBorderBrush"] = UiKit.Brush("AppBorderStrongBrush");
        captureResources["ButtonBorderBrushPointerOver"] = UiKit.Brush("AppFocusRingBrush");
        captureResources["ButtonBorderBrushPressed"] = UiKit.Brush("AppFocusRingBrush");
        _captureButton.Click += (_, _) => _captureButton.Focus(FocusState.Programmatic);
        _captureButton.Loaded += (_, _) => _captureButton.Focus(FocusState.Programmatic);

        _hintText = UiKit.Text(
            "Hold Ctrl, Alt or Win with a letter, number, F-key, Space, Tab or Enter.",
            UiTextStyle.Caption,
            wrap: true);
        _hintText.MinHeight = 34;

        _clearButton = UiKit.SecondaryButton(Loc.Get("shortcutpicker.clear"), ClearCapture);
        _clearButton.HorizontalAlignment = HorizontalAlignment.Left;
        _clearButton.Visibility = _allowNone ? Visibility.Visible : Visibility.Collapsed;

        var cancelButton = UiKit.SecondaryButton(Loc.Get("shortcutpicker.cancel"), () => Close());
        _saveButton = UiKit.PrimaryButton(Loc.Get("shortcutpicker.save"), Save);
        _saveButton.IsEnabled = false;

        var buttons = new Grid { ColumnSpacing = UiTokens.Space2, Margin = new Thickness(0, 4, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_clearButton, 0);
        Grid.SetColumn(cancelButton, 1);
        Grid.SetColumn(_saveButton, 2);
        buttons.Children.Add(_clearButton);
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(_saveButton);

        var heading = new StackPanel { Spacing = UiTokens.Space1 };
        heading.Children.Add(UiKit.Text("Change shortcut", UiTextStyle.Title));
        heading.Children.Add(UiKit.Text($"Press the keys you want to use for {label}.", UiTextStyle.Secondary, wrap: true));

        var stack = new StackPanel
        {
            Spacing = UiTokens.Space3,
            Children =
            {
                heading,
                _captureButton,
                _hintText,
                buttons,
            },
        };
        stack.Margin = new Thickness(24, 20, 24, 22);

        var root = new Grid { Background = UiKit.Brush("AppCanvasBrush") };
        root.Children.Add(stack);
        UiKit.ApplyControlResources(root);
        root.PreviewKeyDown += OnPreviewKeyDown;
        root.PreviewKeyUp += OnPreviewKeyUp;
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), true);
        Content = root;

        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                // Focus after activation has settled, so the first key press
                // is captured without needing a click first.
                DispatcherQueue.TryEnqueue(() => _captureButton.Focus(FocusState.Programmatic));
            }
        };
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Clicking anywhere that isn't a button puts keyboard focus back on
        // the capture box, so the next key press is captured.
        var current = e.OriginalSource as DependencyObject;
        while (current != null)
        {
            if (current is Button)
            {
                return;
            }
            current = VisualTreeHelper.GetParent(current);
        }

        _captureButton.Focus(FocusState.Programmatic);
    }

    public static void Show(AppState state, string propertyName, string label, Action? onChanged = null)
    {
        (App.Current as App)?.GetOrCreateWindow(
            $"shortcut-picker:{propertyName}",
            () => new ShortcutPickerWindow(state, propertyName, label, onChanged));
    }

    private static bool IsDown(VirtualKey key)
    {
        var state = InputKeyboardSource.GetKeyStateForCurrentThread(key);
        return (state & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var key = e.Key;

        if (ShortcutKeys.IsModifier(key))
        {
            e.Handled = true;
            UpdateModifierPreview();
            return;
        }

        var ctrl = IsDown(VirtualKey.Control);
        var alt = IsDown(VirtualKey.Menu);
        var shift = IsDown(VirtualKey.Shift);
        var win = IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows);

        // Esc on its own cancels; Ctrl+Esc (or similar) can still be captured.
        if (key == VirtualKey.Escape && !ctrl && !alt && !shift && !win)
        {
            e.Handled = true;
            Close();
            return;
        }

        // Focus is on Cancel/Save: let Enter/Space activate that button.
        if (_captureButton.FocusState == FocusState.Unfocused
            && (key == VirtualKey.Enter || key == VirtualKey.Space))
        {
            return;
        }

        e.Handled = true;

        if (!ctrl && !alt && !win)
        {
            ShowHint("Hold Ctrl, Alt or Win with the key so it doesn't block normal typing.", warning: false);
            return;
        }

        var keyName = ShortcutKeys.KeyName(key);
        if (keyName.Length == 0)
        {
            ShowHint("That key can't be used. Try a letter, number, F-key, Space, Tab or Enter.", warning: false);
            return;
        }

        var candidate = ShortcutKeys.FromKey(key, ctrl, alt, shift, win);
        if (candidate is null)
        {
            ShowHint("Hold Ctrl, Alt or Win with the key so it doesn't block normal typing.", warning: false);
            return;
        }

        var conflict = ConflictWith(candidate);
        if (conflict != null)
        {
            ShowHint($"{candidate.Display} is already used for {conflict}. Pick a different combination.", warning: true);
            return;
        }

        _captured = candidate;
        _hasCapture = true;
        _captureText.Text = candidate.Display;
        _saveButton.IsEnabled = true;
        ShowHint("Click Save to keep this shortcut.", warning: false);
    }

    private void OnPreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!_hasCapture)
        {
            UpdateModifierPreview();
        }
    }

    private void UpdateModifierPreview()
    {
        if (_hasCapture)
        {
            return;
        }

        var mods = ShortcutKeys.ModifierString(
            IsDown(VirtualKey.Control),
            IsDown(VirtualKey.Menu),
            IsDown(VirtualKey.Shift),
            IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows));

        _captureText.Text = mods.Length > 0 ? mods + "+…" : "Press your shortcut";
    }

    private string? ConflictWith(Shortcut candidate)
    {
        var c = _state.Companion;
        if (_propertyName != "Talk" && ShortcutKeys.Same(c.Talk, candidate)) return "Talk (hold)";
        if (_propertyName != "Open" && ShortcutKeys.Same(c.Open, candidate)) return "Open command box";
        if (_propertyName != "Stop" && ShortcutKeys.Same(c.Stop, candidate)) return "Extra stop key";
        return null;
    }

    private void ClearCapture()
    {
        _captured = null;
        _hasCapture = true;
        _captureText.Text = "None";
        _saveButton.IsEnabled = true;
        ShowHint("Click Save to disable the extra stop key.", warning: false);
    }

    private void ShowHint(string text, bool warning)
    {
        _hintText.Text = text;
        _hintText.Foreground = UiKit.Brush(warning ? "AppTextPrimaryBrush" : "AppTextSecondaryBrush");
        _hintText.FontWeight = warning
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void Save()
    {
        if (!_hasCapture)
        {
            return;
        }

        var original = _state.Companion;
        var next = original.Clone();
        switch (_propertyName)
        {
            case "Talk":
                if (_captured != null) next.Talk = _captured;
                break;
            case "Open":
                next.Open = _captured;
                break;
            case "Stop":
                next.Stop = _captured;
                break;
            default:
                return;
        }

        // Setting Companion saves it and makes SystemTrayManager re-register
        // the global hotkeys synchronously, so the conflict notes below are
        // already up to date on the next line.
        _state.Companion = next;

        var failure = _propertyName switch
        {
            "Talk" => _state.TalkMovedNote,
            "Open" => _state.OpenShortcutNote,
            "Stop" => _state.ShortcutNote,
            _ => null
        };

        if (failure != null)
        {
            // Put the old shortcut back (this also re-registers it and clears
            // the note) and let the user try another combination.
            _state.Companion = original;
            ShowHint(failure, warning: true);
            return;
        }

        _onChanged?.Invoke();
        Close();
    }
}
