using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;

namespace VoxClick.Windows.UI;

public enum UiTextStyle
{
    Display,
    Title,
    Section,
    CardTitle,
    Body,
    BodyStrong,
    Secondary,
    Meta,
    Caption,
    Keycap,
    Mono,
    MonoSmall,
}

public enum UiButtonKind
{
    Primary,
    Secondary,
    Ghost,
}

public enum UiStatusTone
{
    Neutral,
    Pending,
    Success,
    Error,
}

/// <summary>
/// Shared component factories for VoxClick's monochrome design system. New
/// surfaces should use these instead of hard-coded colors, radii and type sizes.
/// </summary>
public static class UiKit
{
    public static SolidColorBrush Brush(string key) => ThemeManager.Brush(key);

    public static global::Windows.UI.Color Color(string key) => ThemeManager.Color(key);

    public static FrameworkElement Icon(AppIconKind kind, double size = 16, string? brushKey = null)
    {
        return AppIcons.Create(kind, size, brushKey == null ? null : Brush(brushKey));
    }

    public static TextBlock Text(string text, UiTextStyle style = UiTextStyle.Body, bool wrap = false)
    {
        var block = new TextBlock
        {
            Text = text ?? string.Empty,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        ApplyTextStyle(block, style);
        return block;
    }

    public static void ApplyTextStyle(TextBlock block, UiTextStyle style)
    {
        if (block == null) return;

        var useDisplay = style is UiTextStyle.Display or UiTextStyle.Title;
        var useMono = style is UiTextStyle.Keycap or UiTextStyle.Mono or UiTextStyle.MonoSmall;
        block.FontFamily = new FontFamily(
            useMono ? UiTokens.FontMonoFamily :
            useDisplay ? UiTokens.FontDisplayFamily :
            UiTokens.FontTextFamily);

        switch (style)
        {
            case UiTextStyle.Display:
                block.FontSize = UiTokens.FontDisplay;
                block.LineHeight = UiTokens.LineDisplay;
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
            case UiTextStyle.Title:
                block.FontSize = UiTokens.FontTitle;
                block.LineHeight = UiTokens.LineTitle;
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
            case UiTextStyle.Section:
                block.FontSize = UiTokens.FontSection;
                block.LineHeight = UiTokens.LineSection;
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
            case UiTextStyle.CardTitle:
                block.FontSize = UiTokens.FontCardTitle;
                block.LineHeight = UiTokens.LineCardTitle;
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
            case UiTextStyle.BodyStrong:
                block.FontSize = UiTokens.FontBody;
                block.LineHeight = UiTokens.LineBody;
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
            case UiTextStyle.Secondary:
                block.FontSize = UiTokens.FontBody;
                block.LineHeight = UiTokens.LineBody;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                block.Foreground = Brush("AppTextSecondaryBrush");
                break;
            case UiTextStyle.Meta:
                block.FontSize = UiTokens.FontMeta;
                block.LineHeight = UiTokens.LineMeta;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                block.Foreground = Brush("AppTextSecondaryBrush");
                break;
            case UiTextStyle.Caption:
                block.FontSize = UiTokens.FontMeta;
                block.LineHeight = UiTokens.LineMeta;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                block.Foreground = Brush("AppTextMutedBrush");
                break;
            case UiTextStyle.Keycap:
                block.FontSize = UiTokens.FontKeycap;
                block.LineHeight = UiTokens.LineKeycap;
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                block.Foreground = Brush("AppTextSecondaryBrush");
                break;
            case UiTextStyle.Mono:
                block.FontSize = UiTokens.FontBody;
                block.LineHeight = UiTokens.LineBody;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
            case UiTextStyle.MonoSmall:
                block.FontSize = UiTokens.FontMeta;
                block.LineHeight = UiTokens.LineMeta;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                block.Foreground = Brush("AppTextSecondaryBrush");
                break;
            default:
                block.FontSize = UiTokens.FontBody;
                block.LineHeight = UiTokens.LineBody;
                block.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                block.Foreground = Brush("AppTextPrimaryBrush");
                break;
        }
    }

    public static Border Card(
        UIElement child,
        double padding = UiTokens.Space4,
        double radius = UiTokens.RadiusSheet,
        bool raised = false,
        bool bordered = true)
    {
        return new Border
        {
            Background = Brush(raised ? "AppSurfaceRaisedBrush" : "AppSurfaceBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = bordered ? new Thickness(1) : new Thickness(0),
            CornerRadius = new CornerRadius(radius),
            Padding = new Thickness(padding),
            Child = child,
        };
    }

    public static Border StatusBanner(out TextBlock text, string initial = "", UiStatusTone tone = UiStatusTone.Neutral)
    {
        text = Text(initial, UiTextStyle.Caption, wrap: true);
        var banner = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = text,
        };
        ApplyStatusTone(banner, text, tone);
        if (string.IsNullOrWhiteSpace(initial)) banner.Visibility = Visibility.Collapsed;
        return banner;
    }

    public static void SetStatusBanner(Border? banner, TextBlock? text, string message, UiStatusTone tone)
    {
        if (banner == null || text == null) return;
        text.Text = message ?? "";
        ApplyStatusTone(banner, text, tone);
        AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetName(banner, message ?? "");
        banner.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    public static void AddEscapeAccelerator(UIElement target, Action onEscape)
    {
        var esc = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = global::Windows.System.VirtualKey.Escape,
        };
        esc.Invoked += (_, args) =>
        {
            args.Handled = true;
            onEscape();
        };
        target.KeyboardAccelerators.Add(esc);
    }

    private static void ApplyStatusTone(Border banner, TextBlock text, UiStatusTone tone)
    {
        if (tone == UiStatusTone.Neutral)
        {
            banner.Background = Brush("AppSurfaceSunkenBrush");
            banner.BorderBrush = Brush("AppBorderSubtleBrush");
            text.Foreground = Brush("AppTextSecondaryBrush");
            text.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            return;
        }
        if (tone == UiStatusTone.Pending)
        {
            banner.Background = Brush("AppSurfaceRaisedBrush");
            banner.BorderBrush = Brush("AppBorderStrongBrush");
            text.Foreground = Brush("AppTextSecondaryBrush");
            text.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            return;
        }

        var dark = ThemeManager.CurrentTheme == AppTheme.Dark;
        var success = tone == UiStatusTone.Success;
        global::Windows.UI.Color background;
        global::Windows.UI.Color border;
        global::Windows.UI.Color foreground;
        if (success)
        {
            background = dark
                ? global::Windows.UI.Color.FromArgb(48, 34, 197, 94)
                : global::Windows.UI.Color.FromArgb(28, 22, 163, 74);
            border = dark
                ? global::Windows.UI.Color.FromArgb(140, 74, 222, 128)
                : global::Windows.UI.Color.FromArgb(120, 22, 163, 74);
            foreground = dark
                ? global::Windows.UI.Color.FromArgb(255, 134, 239, 172)
                : global::Windows.UI.Color.FromArgb(255, 22, 101, 52);
        }
        else
        {
            background = dark
                ? global::Windows.UI.Color.FromArgb(48, 239, 68, 68)
                : global::Windows.UI.Color.FromArgb(28, 220, 38, 38);
            border = dark
                ? global::Windows.UI.Color.FromArgb(150, 248, 113, 113)
                : global::Windows.UI.Color.FromArgb(120, 220, 38, 38);
            foreground = dark
                ? global::Windows.UI.Color.FromArgb(255, 252, 165, 165)
                : global::Windows.UI.Color.FromArgb(255, 153, 27, 27);
        }
        banner.Background = new SolidColorBrush(background);
        banner.BorderBrush = new SolidColorBrush(border);
        text.Foreground = new SolidColorBrush(foreground);
        text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
    }

    public static Border Root(UIElement child, Thickness? padding = null)
    {
        return new Border
        {
            Background = Brush("AppCanvasBrush"),
            Padding = padding ?? new Thickness(0),
            Child = child,
        };
    }

    public static StackPanel Section(string title, string? description, params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = UiTokens.Space3 };
        var header = new StackPanel { Spacing = UiTokens.Space1 };
        header.Children.Add(Text(title, UiTextStyle.Section));
        if (!string.IsNullOrWhiteSpace(description))
        {
            header.Children.Add(Text(description!, UiTextStyle.Secondary, wrap: true));
        }
        stack.Children.Add(header);
        foreach (var child in children)
        {
            if (child != null) stack.Children.Add(child);
        }
        return stack;
    }

    public static Border SettingRow(string title, string? description, FrameworkElement? control, AppIconKind? icon = null)
    {
        var grid = new Grid
        {
            ColumnSpacing = UiTokens.Space3,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var column = 0;
        if (icon.HasValue)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var glyph = AppIcons.Create(icon.Value, 18, Brush("AppTextSecondaryBrush"));
            glyph.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(glyph, column++);
            grid.Children.Add(glyph);
        }

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labels = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Text(title, UiTextStyle.BodyStrong, wrap: true),
            },
        };
        if (!string.IsNullOrWhiteSpace(description))
        {
            labels.Children.Add(Text(description!, UiTextStyle.Meta, wrap: true));
        }

        Grid.SetColumn(labels, column++);
        grid.Children.Add(labels);

        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(control, column);
            grid.Children.Add(control);
        }

        return new Border
        {
            Padding = new Thickness(UiTokens.Space4, UiTokens.Space3, UiTokens.Space4, UiTokens.Space3),
            Background = null,
            Child = grid,
        };
    }

    public static Border Divider()
    {
        return new Border
        {
            Height = 1,
            Background = Brush("AppBorderSubtleBrush"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    public static Button PrimaryButton(string text, Action? onClick = null, AppIconKind? icon = null)
    {
        return CreateButton(text, UiButtonKind.Primary, icon, onClick);
    }

    public static Button SecondaryButton(string text, Action? onClick = null, AppIconKind? icon = null)
    {
        return CreateButton(text, UiButtonKind.Secondary, icon, onClick);
    }

    public static Button GhostButton(string text, Action? onClick = null, AppIconKind? icon = null)
    {
        return CreateButton(text, UiButtonKind.Ghost, icon, onClick);
    }

    public static Button IconButton(AppIconKind icon, string tooltip, Action? onClick = null, double size = 32)
    {
        var button = new Button
        {
            Width = size,
            Height = size,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(size / 2.0),
            Content = AppIcons.Create(icon, Math.Min(18, size * 0.56), Brush("AppTextSecondaryBrush")),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ApplyButtonVisuals(button, UiButtonKind.Ghost, compact: true);
        ToolTipService.SetToolTip(button, tooltip);
        AutomationProperties.SetName(button, tooltip);
        if (onClick != null) button.Click += (_, _) => onClick();
        return button;
    }

    public static Border Keycap(string text)
    {
        return new Border
        {
            Background = Brush("AppSurfaceRaisedBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text ?? string.Empty,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = UiTokens.FontKeycap,
                FontFamily = new FontFamily(UiTokens.FontMonoFamily),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Brush("AppTextSecondaryBrush"),
                LineHeight = UiTokens.LineKeycap,
            },
        };
    }

    /// <summary>Rounded square icon badge used by onboarding, dialogs and empty states.</summary>
    public static Border IconBadge(AppIconKind icon, double size = 40, bool accent = false, double radius = -1)
    {
        var glyph = AppIcons.Create(icon, size * 0.48, Brush(accent ? "AppAccentTextBrush" : "AppTextSecondaryBrush"));
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius < 0 ? size * 0.28 : radius),
            Background = Brush(accent ? "AppAccentBrush" : "AppSurfaceRaisedBrush"),
            BorderBrush = Brush(accent ? "AppAccentBrush" : "AppBorderSubtleBrush"),
            BorderThickness = new Thickness(accent ? 0 : 1),
            Child = glyph,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static StackPanel Field(string label, UIElement control, string? hint = null)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Text(label, UiTextStyle.BodyStrong));
        if (control is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Stretch;
            if (double.IsNaN(element.Width))
            {
                element.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            if (string.IsNullOrEmpty(AutomationProperties.GetName(element)) && !string.IsNullOrWhiteSpace(label))
            {
                AutomationProperties.SetName(element, label);
            }
        }
        stack.Children.Add(control);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            stack.Children.Add(Text(hint!, UiTextStyle.Caption, wrap: true));
        }
        return stack;
    }

    public static TextBox TextInput(string placeholder, string? text = null, bool multiline = false, double minHeight = 38)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder,
            Text = text ?? string.Empty,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = minHeight,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontBody,
            Foreground = Brush("AppTextPrimaryBrush"),
            Background = Brush("AppSurfaceSunkenBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
        };
        StyleInput(box);
        if (!string.IsNullOrWhiteSpace(placeholder))
        {
            AutomationProperties.SetName(box, placeholder);
        }
        return box;
    }

    public static PasswordBox PasswordInput(string placeholder, string? password = null)
    {
        var box = new PasswordBox
        {
            PlaceholderText = placeholder,
            Password = password ?? string.Empty,
            MinHeight = 38,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontBody,
            Foreground = Brush("AppTextPrimaryBrush"),
            Background = Brush("AppSurfaceSunkenBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
        };
        StyleInput(box);
        if (!string.IsNullOrWhiteSpace(placeholder))
        {
            AutomationProperties.SetName(box, placeholder);
        }
        return box;
    }

    /// <summary>Recessed, monochrome field styling for TextBox and PasswordBox.</summary>
    public static void StyleInput(FrameworkElement control)
    {
        if (control is TextBox textBox)
        {
            textBox.Background = Brush("AppSurfaceSunkenBrush");
            textBox.BorderBrush = Brush("AppBorderSubtleBrush");
            textBox.Foreground = Brush("AppTextPrimaryBrush");
        }
        else if (control is PasswordBox passwordBox)
        {
            passwordBox.Background = Brush("AppSurfaceSunkenBrush");
            passwordBox.BorderBrush = Brush("AppBorderSubtleBrush");
            passwordBox.Foreground = Brush("AppTextPrimaryBrush");
        }

        var resources = control.Resources;
        resources["TextControlBackground"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlBackgroundPointerOver"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlBackgroundFocused"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlBackgroundDisabled"] = Brush("AppSurfaceBrush");
        resources["TextControlBorderBrush"] = Brush("AppBorderSubtleBrush");
        resources["TextControlBorderBrushPointerOver"] = Brush("AppBorderStrongBrush");
        resources["TextControlBorderBrushFocused"] = Brush("AppFocusRingBrush");
        resources["TextControlBorderBrushDisabled"] = Brush("AppBorderSubtleBrush");
        resources["TextControlForeground"] = Brush("AppTextPrimaryBrush");
        resources["TextControlForegroundPointerOver"] = Brush("AppTextPrimaryBrush");
        resources["TextControlForegroundFocused"] = Brush("AppTextPrimaryBrush");
        resources["TextControlForegroundDisabled"] = Brush("AppTextMutedBrush");
        resources["TextControlPlaceholderForeground"] = Brush("AppTextMutedBrush");
        resources["TextControlPlaceholderForegroundPointerOver"] = Brush("AppTextMutedBrush");
        resources["TextControlPlaceholderForegroundFocused"] = Brush("AppTextMutedBrush");
        resources["TextControlPlaceholderForegroundDisabled"] = Brush("AppTextMutedBrush");
        resources["TextControlButtonBackground"] = Brush("AppSurfaceRaisedBrush");
        resources["TextControlButtonBackgroundPointerOver"] = Brush("AppSurfaceHoverBrush");
        resources["TextControlButtonBackgroundPressed"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlButtonForeground"] = Brush("AppTextSecondaryBrush");
    }

    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    /// <summary>Show a user-facing error message.</summary>
    /// <param name="xamlRoot">The XamlRoot to associate the dialog with (e.g., page's this.XamlRoot).</param>
    public static void ShowError(string message, Microsoft.UI.Xaml.XamlRoot xamlRoot)
    {
        if (xamlRoot == null) return;
        var dialog = new ContentDialog
        {
            Title = Loc.Get("common.error"),
            Content = message,
            CloseButtonText = Loc.Get("common.ok"),
            XamlRoot = xamlRoot,
        };
        _ = ShowQueuedAsync(dialog);
    }

    /// <summary>Show a user-facing success message.</summary>
    /// <param name="xamlRoot">The XamlRoot to associate the dialog with (e.g., page's this.XamlRoot).</param>
    public static void ShowSuccess(string message, Microsoft.UI.Xaml.XamlRoot xamlRoot)
    {
        if (xamlRoot == null) return;
        var dialog = new ContentDialog
        {
            Title = Loc.Get("common.success"),
            Content = message,
            CloseButtonText = Loc.Get("common.ok"),
            XamlRoot = xamlRoot,
        };
        _ = ShowQueuedAsync(dialog);
    }

    private static async Task ShowQueuedAsync(ContentDialog dialog)
    {
        await DialogGate.WaitAsync();
        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // WinUI throws COMException when a dialog cannot open (root
            // unloaded, another ContentDialog still active). Notifications
            // must never take the app down.
        }
        finally
        {
            DialogGate.Release();
        }
    }

    /// <summary>Show a confirmation dialog and return true when the user confirms.</summary>
    /// <param name="xamlRoot">The XamlRoot to associate the dialog with (e.g., page's this.XamlRoot).</param>
    public static async Task<bool> ShowConfirm(string message, Microsoft.UI.Xaml.XamlRoot xamlRoot)
    {
        if (xamlRoot == null) return false;
        var content = new ContentDialog
        {
            Title = Loc.Get("common.confirm"),
            Content = message,
            PrimaryButtonText = Loc.Get("common.yes"),
            SecondaryButtonText = Loc.Get("common.no"),
            DefaultButton = ContentDialogButton.Secondary,
            XamlRoot = xamlRoot,
        };
        await DialogGate.WaitAsync();
        try
        {
            var result = await content.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
        finally
        {
            DialogGate.Release();
        }
    }

    /// <summary>Monochrome dropdown styling, including its popup items.</summary>
    public static void StyleSelect(ComboBox combo)
    {
        if (combo == null) return;
        combo.FontFamily = new FontFamily(UiTokens.FontTextFamily);
        combo.FontSize = UiTokens.FontBody;
        combo.Foreground = Brush("AppTextPrimaryBrush");
        combo.Background = Brush("AppSurfaceSunkenBrush");
        combo.BorderBrush = Brush("AppBorderSubtleBrush");
        combo.BorderThickness = new Thickness(1);
        combo.CornerRadius = new CornerRadius(UiTokens.RadiusSmall);
        if (double.IsNaN(combo.MinHeight)) combo.MinHeight = 38;

        var resources = combo.Resources;
        resources["ComboBoxBackground"] = Brush("AppSurfaceSunkenBrush");
        resources["ComboBoxBackgroundPointerOver"] = Brush("AppSurfaceRaisedBrush");
        resources["ComboBoxBackgroundPressed"] = Brush("AppSurfaceRaisedBrush");
        resources["ComboBoxBackgroundFocused"] = Brush("AppSurfaceSunkenBrush");
        resources["ComboBoxBackgroundDisabled"] = Brush("AppSurfaceBrush");
        resources["ComboBoxBorderBrush"] = Brush("AppBorderSubtleBrush");
        resources["ComboBoxBorderBrushPointerOver"] = Brush("AppBorderStrongBrush");
        resources["ComboBoxBorderBrushPressed"] = Brush("AppBorderStrongBrush");
        resources["ComboBoxBorderBrushFocused"] = Brush("AppFocusRingBrush");
        resources["ComboBoxBorderBrushDisabled"] = Brush("AppBorderSubtleBrush");
        resources["ComboBoxForeground"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxForegroundPointerOver"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxForegroundPressed"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxForegroundFocused"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxForegroundDisabled"] = Brush("AppTextMutedBrush");
        resources["ComboBoxPlaceholderTextForeground"] = Brush("AppTextMutedBrush");
        resources["ComboBoxDropDownBackground"] = Brush("AppSurfaceRaisedBrush");
        resources["ComboBoxDropDownBorderBrush"] = Brush("AppBorderSubtleBrush");
        resources["ComboBoxDropDownForeground"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxDropDownGlyphForeground"] = Brush("AppTextSecondaryBrush");
        resources["ComboBoxDropDownGlyphForegroundPointerOver"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxDropDownGlyphForegroundPressed"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxItemBackgroundPointerOver"] = Brush("AppSurfaceHoverBrush");
        resources["ComboBoxItemBackgroundSelected"] = Brush("AppSurfaceRaisedBrush");
        resources["ComboBoxItemBackgroundSelectedPointerOver"] = Brush("AppSurfaceHoverBrush");
        resources["ComboBoxItemBackgroundSelectedPressed"] = Brush("AppSurfaceSunkenBrush");
        resources["ComboBoxItemBackgroundPressed"] = Brush("AppSurfaceSunkenBrush");
        resources["ComboBoxItemForeground"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxItemForegroundPointerOver"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxItemForegroundSelected"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxItemForegroundSelectedPointerOver"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxItemForegroundSelectedPressed"] = Brush("AppTextPrimaryBrush");
        resources["ComboBoxItemPillFillBrush"] = Brush("AppAccentBrush");
        resources["ComboBoxLightDismissOverlayBackground"] = Brush("AppScrimBrush");
        resources["TextControlBackground"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlBackgroundPointerOver"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlBackgroundFocused"] = Brush("AppSurfaceSunkenBrush");
        resources["TextControlBorderBrush"] = Brush("AppBorderSubtleBrush");
        resources["TextControlBorderBrushPointerOver"] = Brush("AppBorderStrongBrush");
        resources["TextControlBorderBrushFocused"] = Brush("AppFocusRingBrush");
        resources["TextControlForeground"] = Brush("AppTextPrimaryBrush");
        resources["TextControlPlaceholderForeground"] = Brush("AppTextMutedBrush");
    }

    /// <summary>
    /// Overrides WinUI's system-accent control brushes on a root element so
    /// toggles, sliders, progress bars and radio buttons stay monochrome in the
    /// active light or dark theme.
    /// </summary>
    public static void ApplyControlResources(FrameworkElement root)
    {
        if (root == null) return;
        var r = root.Resources;

        r["ToggleSwitchFillOn"] = Brush("AppAccentBrush");
        r["ToggleSwitchFillOnPointerOver"] = Brush("AppAccentHoverBrush");
        r["ToggleSwitchFillOnPressed"] = Brush("AppAccentPressedBrush");
        r["ToggleSwitchFillOnDisabled"] = Brush("AppBorderStrongBrush");
        r["ToggleSwitchFillOff"] = Brush("AppSurfaceRaisedBrush");
        r["ToggleSwitchFillOffPointerOver"] = Brush("AppSurfaceHoverBrush");
        r["ToggleSwitchFillOffPressed"] = Brush("AppSurfaceSunkenBrush");
        r["ToggleSwitchFillOffDisabled"] = Brush("AppSurfaceBrush");
        r["ToggleSwitchStrokeOn"] = Brush("AppAccentBrush");
        r["ToggleSwitchStrokeOnPointerOver"] = Brush("AppAccentHoverBrush");
        r["ToggleSwitchStrokeOnPressed"] = Brush("AppAccentPressedBrush");
        r["ToggleSwitchStrokeOnDisabled"] = Brush("AppBorderStrongBrush");
        r["ToggleSwitchStrokeOff"] = Brush("AppBorderStrongBrush");
        r["ToggleSwitchStrokeOffPointerOver"] = Brush("AppBorderStrongBrush");
        r["ToggleSwitchStrokeOffPressed"] = Brush("AppBorderStrongBrush");
        r["ToggleSwitchStrokeOffDisabled"] = Brush("AppBorderSubtleBrush");
        r["ToggleSwitchKnobFillOn"] = Brush("AppAccentTextBrush");
        r["ToggleSwitchKnobFillOnPointerOver"] = Brush("AppAccentTextBrush");
        r["ToggleSwitchKnobFillOnPressed"] = Brush("AppAccentTextBrush");
        r["ToggleSwitchKnobFillOnDisabled"] = Brush("AppTextMutedBrush");
        r["ToggleSwitchKnobFillOff"] = Brush("AppTextSecondaryBrush");
        r["ToggleSwitchKnobFillOffPointerOver"] = Brush("AppTextPrimaryBrush");
        r["ToggleSwitchKnobFillOffPressed"] = Brush("AppTextPrimaryBrush");
        r["ToggleSwitchKnobFillOffDisabled"] = Brush("AppTextMutedBrush");
        r["ToggleSwitchHeaderForeground"] = Brush("AppTextPrimaryBrush");
        r["ToggleSwitchContentForeground"] = Brush("AppTextSecondaryBrush");

        r["SliderTrackValueFill"] = Brush("AppAccentBrush");
        r["SliderTrackValueFillPointerOver"] = Brush("AppAccentHoverBrush");
        r["SliderTrackValueFillPressed"] = Brush("AppAccentPressedBrush");
        r["SliderTrackValueFillDisabled"] = Brush("AppTextMutedBrush");
        r["SliderTrackFill"] = Brush("AppBorderSubtleBrush");
        r["SliderTrackFillPointerOver"] = Brush("AppBorderStrongBrush");
        r["SliderTrackFillPressed"] = Brush("AppBorderStrongBrush");
        r["SliderTrackFillDisabled"] = Brush("AppBorderSubtleBrush");
        r["SliderThumbBackground"] = Brush("AppAccentBrush");
        r["SliderThumbBackgroundPointerOver"] = Brush("AppAccentHoverBrush");
        r["SliderThumbBackgroundPressed"] = Brush("AppAccentPressedBrush");
        r["SliderThumbBackgroundDisabled"] = Brush("AppTextMutedBrush");
        r["SliderThumbBorderBrush"] = Brush("AppAccentBrush");

        r["ProgressBarForeground"] = Brush("AppAccentBrush");
        r["ProgressBarBackground"] = Brush("AppSurfaceSunkenBrush");

        r["RadioButtonOuterEllipseStroke"] = Brush("AppBorderStrongBrush");
        r["RadioButtonOuterEllipseFill"] = Brush("AppSurfaceSunkenBrush");
        r["RadioButtonOuterEllipseCheckedStroke"] = Brush("AppAccentBrush");
        r["RadioButtonOuterEllipseCheckedFill"] = Brush("AppAccentBrush");
        r["RadioButtonOuterEllipseStrokePointerOver"] = Brush("AppTextPrimaryBrush");
        r["RadioButtonOuterEllipseFillPointerOver"] = Brush("AppSurfaceRaisedBrush");
        r["RadioButtonOuterEllipseCheckedStrokePointerOver"] = Brush("AppAccentHoverBrush");
        r["RadioButtonOuterEllipseCheckedFillPointerOver"] = Brush("AppAccentHoverBrush");
        r["RadioButtonOuterEllipseStrokePressed"] = Brush("AppTextPrimaryBrush");
        r["RadioButtonOuterEllipseFillPressed"] = Brush("AppSurfaceRaisedBrush");
        r["RadioButtonOuterEllipseCheckedStrokePressed"] = Brush("AppAccentPressedBrush");
        r["RadioButtonOuterEllipseCheckedFillPressed"] = Brush("AppAccentPressedBrush");
        r["RadioButtonOuterEllipseStrokeDisabled"] = Brush("AppBorderSubtleBrush");
        r["RadioButtonOuterEllipseFillDisabled"] = Brush("AppSurfaceBrush");
        r["RadioButtonOuterEllipseCheckedStrokeDisabled"] = Brush("AppTextMutedBrush");
        r["RadioButtonOuterEllipseCheckedFillDisabled"] = Brush("AppTextMutedBrush");
        r["RadioButtonCheckGlyphFill"] = Brush("AppAccentTextBrush");
        r["RadioButtonCheckGlyphFillPointerOver"] = Brush("AppAccentTextBrush");
        r["RadioButtonCheckGlyphFillPressed"] = Brush("AppAccentTextBrush");
        r["RadioButtonCheckGlyphFillDisabled"] = Brush("AppAccentTextBrush");

        StyleInput(root);
    }

    public static Border Chip(string text, AppIconKind? icon = null, Action? onRemove = null)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (icon.HasValue)
        {
            var glyph = AppIcons.Create(icon.Value, 14, Brush("AppTextSecondaryBrush"));
            glyph.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(glyph);
        }

        row.Children.Add(new TextBlock
        {
            Text = text ?? string.Empty,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontMeta,
            LineHeight = UiTokens.LineMeta,
            Foreground = Brush("AppTextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        });

        if (onRemove != null)
        {
            var remove = IconButton(AppIconKind.Close, "Remove", onRemove, size: 20);
            remove.Margin = new Thickness(2, 0, -4, 0);
            row.Children.Add(remove);
        }

        return new Border
        {
            Background = Brush("AppSurfaceRaisedBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusPill),
            Padding = new Thickness(10, 5, onRemove == null ? 10 : 6, 5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = row,
        };
    }

    public static StackPanel Status(string label, bool active = true)
    {
        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Brush(active ? "AppAccentBrush" : "AppTextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = Text(label, UiTextStyle.Meta);
        text.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { dot, text },
        };
    }

    public static void ConfigureWindow(
        Window window,
        string title,
        int widthDip,
        int heightDip,
        bool resizable = true,
        bool center = true,
        bool mica = true,
        bool extendContentIntoTitleBar = true)
    {
        if (window == null) return;

        window.Title = title;
        if (mica && window.SystemBackdrop == null)
        {
            window.SystemBackdrop = new MicaBackdrop();
        }

        window.SetSize(widthDip, heightDip);
        if (center) CenterWindow(window);

        try
        {
            if (window.AppWindow?.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = resizable;
                presenter.IsMaximizable = resizable;
                presenter.IsMinimizable = true;
            }
        }
        catch
        {
            // Presenter state is best-effort on older Windows builds.
        }

        try
        {
            if (extendContentIntoTitleBar && window.AppWindow?.TitleBar != null)
            {
                window.AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
            }
        }
        catch
        {
            // Some custom/chrome-less windows do not expose a title bar.
        }

        CaptureExclusion.Apply(window);
        ThemeManager.RegisterWindow(window);
    }

    public static void CenterWindow(Window window)
    {
        try
        {
            var bounds = DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
            var size = window.AppWindow.Size;
            var x = bounds.X + Math.Max(0, (bounds.Width - size.Width) / 2);
            var y = bounds.Y + Math.Max(0, (bounds.Height - size.Height) / 2);
            window.AppWindow.MoveAndResize(new RectInt32(x, y, size.Width, size.Height));
        }
        catch
        {
            // If the window has no presenter yet, leave it at the OS default position.
        }
    }

    private static Button CreateButton(string text, UiButtonKind kind, AppIconKind? icon, Action? onClick)
    {
        var button = new Button
        {
            MinHeight = 34,
            Padding = new Thickness(16, 8, 16, 8),
            CornerRadius = new CornerRadius(17),
            VerticalAlignment = VerticalAlignment.Center,
            Content = BuildButtonContent(text, kind, icon),
        };
        ApplyButtonVisuals(button, kind, compact: false);
        if (!string.IsNullOrWhiteSpace(text))
        {
            AutomationProperties.SetName(button, text);
        }
        if (onClick != null) button.Click += (_, _) => onClick();
        return button;
    }

    private static FrameworkElement BuildButtonContent(string text, UiButtonKind kind, AppIconKind? icon)
    {
        if (!icon.HasValue)
        {
            return new TextBlock
            {
                Text = text ?? string.Empty,
                FontFamily = new FontFamily(UiTokens.FontTextFamily),
                FontSize = UiTokens.FontBody,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Brush(kind == UiButtonKind.Primary ? "AppAccentTextBrush" : kind == UiButtonKind.Ghost ? "AppTextSecondaryBrush" : "AppTextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var glyphBrush = kind == UiButtonKind.Primary ? "AppAccentTextBrush" : kind == UiButtonKind.Ghost ? "AppTextSecondaryBrush" : "AppTextPrimaryBrush";
        row.Children.Add(AppIcons.Create(icon.Value, 16, Brush(glyphBrush)));
        row.Children.Add(new TextBlock
        {
            Text = text ?? string.Empty,
            FontFamily = new FontFamily(UiTokens.FontTextFamily),
            FontSize = UiTokens.FontBody,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush(glyphBrush),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    public static void ApplyButtonVisuals(Button button, UiButtonKind kind, bool compact = false)
    {
        string background, hover, pressed, foreground, border, borderHover, borderPressed;
        switch (kind)
        {
            case UiButtonKind.Primary:
                background = "AppAccentBrush";
                hover = "AppAccentHoverBrush";
                pressed = "AppAccentPressedBrush";
                foreground = "AppAccentTextBrush";
                border = "AppAccentBrush";
                borderHover = "AppAccentHoverBrush";
                borderPressed = "AppAccentPressedBrush";
                break;
            case UiButtonKind.Ghost:
                background = "Transparent";
                hover = "AppSurfaceHoverBrush";
                pressed = "AppSurfaceRaisedBrush";
                foreground = "AppTextSecondaryBrush";
                border = "Transparent";
                borderHover = "Transparent";
                borderPressed = "Transparent";
                break;
            default:
                background = "AppSurfaceRaisedBrush";
                hover = "AppSurfaceHoverBrush";
                pressed = "AppSurfaceSunkenBrush";
                foreground = "AppTextPrimaryBrush";
                border = "AppBorderSubtleBrush";
                borderHover = "AppBorderStrongBrush";
                borderPressed = "AppBorderStrongBrush";
                break;
        }

        button.Background = ResolveBrush(background);
        button.Foreground = ResolveBrush(foreground);
        button.BorderBrush = ResolveBrush(border);
        button.BorderThickness = new Thickness(kind == UiButtonKind.Secondary ? 1 : 0);
        button.FontFamily = new FontFamily(UiTokens.FontTextFamily);
        button.FontSize = UiTokens.FontBody;
        button.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        if (compact) button.Padding = new Thickness(0);

        var resources = button.Resources;
        resources["ButtonBackground"] = ResolveBrush(background);
        resources["ButtonBackgroundPointerOver"] = ResolveBrush(hover);
        resources["ButtonBackgroundPressed"] = ResolveBrush(pressed);
        resources["ButtonBackgroundDisabled"] = ResolveBrush("AppSurfaceRaisedBrush");
        resources["ButtonForeground"] = ResolveBrush(foreground);
        resources["ButtonForegroundPointerOver"] = ResolveBrush(kind == UiButtonKind.Ghost ? "AppTextPrimaryBrush" : foreground);
        resources["ButtonForegroundPressed"] = ResolveBrush(kind == UiButtonKind.Ghost ? "AppTextPrimaryBrush" : foreground);
        resources["ButtonForegroundDisabled"] = ResolveBrush("AppTextMutedBrush");
        resources["ButtonBorderBrush"] = ResolveBrush(border);
        resources["ButtonBorderBrushPointerOver"] = ResolveBrush(borderHover);
        resources["ButtonBorderBrushPressed"] = ResolveBrush(borderPressed);
        resources["ButtonBorderBrushDisabled"] = ResolveBrush("AppBorderSubtleBrush");
    }

    /// <summary>
    /// BoardUI/affectUI-style status pill with semantic tone dot, hairline border, and Meta typography.
    /// </summary>
    public static Border PhasePill(string phase, UiStatusTone tone = UiStatusTone.Pending)
    {
        var dotBrushKey = tone switch
        {
            UiStatusTone.Success => "AppSuccessBrush",
            UiStatusTone.Error => "AppDangerBrush",
            UiStatusTone.Pending => "AppAccentBrush",
            _ => "AppTextMutedBrush",
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Brush(dotBrushKey),
        });
        row.Children.Add(Text(phase ?? string.Empty, UiTextStyle.Meta));
        return new Border
        {
            Background = Brush("AppSurfaceBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusPill),
            Padding = new Thickness(10, 4, 10, 4),
            Child = row,
        };
    }

    /// <summary>
    /// affectUI-style compact tool-call card showing status dot, mono tool name, optional duration, and detail.
    /// </summary>
    public static Border ToolCallCard(
        string toolName,
        string detail,
        UiStatusTone tone = UiStatusTone.Neutral,
        string? durationLabel = null)
    {
        var dotBrushKey = tone switch
        {
            UiStatusTone.Success => "AppSuccessBrush",
            UiStatusTone.Error => "AppDangerBrush",
            UiStatusTone.Pending => "AppAccentBrush",
            _ => "AppTextMutedBrush",
        };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = Brush(dotBrushKey),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dot, 0);
        header.Children.Add(dot);

        var nameText = Text(toolName ?? "tool", UiTextStyle.MonoSmall);
        Grid.SetColumn(nameText, 1);
        header.Children.Add(nameText);

        if (!string.IsNullOrWhiteSpace(durationLabel))
        {
            var durText = Text(durationLabel, UiTextStyle.Caption);
            Grid.SetColumn(durText, 2);
            header.Children.Add(durText);
        }

        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(header);
        if (!string.IsNullOrWhiteSpace(detail))
            body.Children.Add(Text(detail, UiTextStyle.Meta, wrap: true));

        return new Border
        {
            Background = Brush("AppSurfaceBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusMedium),
            Padding = new Thickness(10, 8, 10, 8),
            Child = body,
        };
    }

    /// <summary>
    /// affectUI-style post-run change summary card with artifact count pill and clickable file links.
    /// </summary>
    public static Border ChangeSummaryCard(
        string summaryText,
        System.Collections.Generic.IReadOnlyList<string> artifacts,
        Action<string>? onOpenFile = null)
    {
        var body = new StackPanel { Spacing = 8 };
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        top.Children.Add(PhasePill(
            artifacts.Count > 0 ? $"{artifacts.Count} artifact{(artifacts.Count == 1 ? "" : "s")}" : "Complete",
            UiStatusTone.Success));
        body.Children.Add(top);

        if (!string.IsNullOrWhiteSpace(summaryText))
            body.Children.Add(Text(summaryText, UiTextStyle.Body, wrap: true));

        if (artifacts.Count > 0)
        {
            var list = new StackPanel { Spacing = 4 };
            foreach (var path in artifacts)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                var target = path;
                var label = System.IO.Path.GetFileName(target);
                if (string.IsNullOrWhiteSpace(label)) label = target;
                var btn = GhostButton(label, onOpenFile == null ? null : () => onOpenFile(target), AppIconKind.External);
                btn.HorizontalAlignment = HorizontalAlignment.Left;
                list.Children.Add(btn);
            }
            body.Children.Add(list);
        }

        return new Border
        {
            Background = Brush("AppSurfaceRaisedBrush"),
            BorderBrush = Brush("AppBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTokens.RadiusLarge),
            Padding = new Thickness(14, 12, 14, 12),
            Child = body,
        };
    }

    private static SolidColorBrush ResolveBrush(string key)
    {
        if (string.Equals(key, "Transparent", StringComparison.Ordinal))
        {
            return new SolidColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }
        return Brush(key);
    }
}
