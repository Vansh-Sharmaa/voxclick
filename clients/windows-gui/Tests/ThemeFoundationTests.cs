using System;
using System.Linq;
using FluentAssertions;
using Xunit;
using VoxClick.Windows.UI;

namespace VoxClick.Windows.Tests;

public class ThemeFoundationTests
{
    [Theory]
    [InlineData(ThemeMode.Light, true, AppTheme.Light)]
    [InlineData(ThemeMode.Light, false, AppTheme.Light)]
    [InlineData(ThemeMode.Dark, true, AppTheme.Dark)]
    [InlineData(ThemeMode.Dark, false, AppTheme.Dark)]
    [InlineData(ThemeMode.System, true, AppTheme.Dark)]
    [InlineData(ThemeMode.System, false, AppTheme.Light)]
    public void Resolve_Follows_Explicit_Mode_And_System_State(ThemeMode mode, bool systemIsDark, AppTheme expected)
    {
        ThemeManager.Resolve(mode, systemIsDark).Should().Be(expected);
    }

    [Theory]
    [InlineData("system", ThemeMode.System)]
    [InlineData("auto", ThemeMode.System)]
    [InlineData("light", ThemeMode.Light)]
    [InlineData("white", ThemeMode.Light)]
    [InlineData("dark", ThemeMode.Dark)]
    [InlineData("black", ThemeMode.Dark)]
    [InlineData("  DARK  ", ThemeMode.Dark)]
    public void TryParseMode_Accepts_Known_Aliases(string value, ThemeMode expected)
    {
        ThemeManager.TryParseMode(value, out var mode).Should().BeTrue();
        mode.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sepia")]
    public void TryParseMode_Rejects_Unknown_Values_And_Falls_Back_To_Default(string value)
    {
        ThemeManager.TryParseMode(value, out var mode).Should().BeFalse();
        mode.Should().Be(ThemeManager.DefaultMode);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void Primary_And_Accent_Text_Meet_WCAG_AAA(AppTheme theme)
    {
        var colors = ThemePalette.For(theme);

        ThemePalette.ContrastRatio(colors.TextPrimary, colors.Canvas).Should().BeGreaterThanOrEqualTo(15);
        ThemePalette.ContrastRatio(colors.TextPrimary, colors.Surface).Should().BeGreaterThanOrEqualTo(15);
        ThemePalette.ContrastRatio(colors.AccentText, colors.Accent).Should().BeGreaterThanOrEqualTo(15);
        ThemePalette.ContrastRatio(colors.Accent, colors.Canvas).Should().BeGreaterThanOrEqualTo(15);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void Secondary_Text_Meets_WCAG_AAA_On_Surfaces(AppTheme theme)
    {
        var colors = ThemePalette.For(theme);

        ThemePalette.ContrastRatio(colors.TextSecondary, colors.Surface).Should().BeGreaterThanOrEqualTo(7);
        ThemePalette.ContrastRatio(colors.TextSecondary, colors.SurfaceRaised).Should().BeGreaterThanOrEqualTo(7);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void Muted_Text_Meets_WCAG_AA_On_Surfaces(AppTheme theme)
    {
        var colors = ThemePalette.For(theme);

        ThemePalette.ContrastRatio(colors.TextMuted, colors.Canvas).Should().BeGreaterThanOrEqualTo(4.5);
        ThemePalette.ContrastRatio(colors.TextMuted, colors.Surface).Should().BeGreaterThanOrEqualTo(4.5);
    }

    [Fact]
    public void Palette_Uses_Neutral_Hues_Without_Color_Accents()
    {
        foreach (var colors in new[] { ThemePalette.Dark, ThemePalette.Light })
        {
            foreach (var hex in PaletteHexValues(colors))
            {
                var color = ThemePalette.ParseHex(hex);
                Math.Abs(color.R - color.G).Should().BeLessThanOrEqualTo(4, $"{hex} should stay neutral");
                Math.Abs(color.G - color.B).Should().BeLessThanOrEqualTo(10, $"{hex} should stay neutral");
            }
        }
    }

    [Fact]
    public void Legacy_Token_Aliases_Resolve_To_Monochrome_Palette()
    {
        ThemePalette.HexFor(AppTheme.Dark, "SurfaceBrush").Should().Be(ThemePalette.Dark.Surface);
        ThemePalette.HexFor(AppTheme.Dark, "SurfaceElevatedBrush").Should().Be(ThemePalette.Dark.SurfaceRaised);
        ThemePalette.HexFor(AppTheme.Dark, "TextPrimaryBrush").Should().Be(ThemePalette.Dark.TextPrimary);
        ThemePalette.HexFor(AppTheme.Dark, "VoxClickPrimaryBrush").Should().Be(ThemePalette.Dark.Accent);
        ThemePalette.HexFor(AppTheme.Light, "BorderFocusBrush").Should().Be(ThemePalette.Light.FocusRing);
        ThemePalette.TryGetHex(ThemePalette.Dark, "does-not-exist", out _).Should().BeFalse();
    }

    [Fact]
    public void ParseHex_Handles_Rgb_And_Argb()
    {
        var opaque = ThemePalette.ParseHex("#FAFAFA");
        opaque.A.Should().Be(255);
        opaque.R.Should().Be(0xFA);
        opaque.G.Should().Be(0xFA);
        opaque.B.Should().Be(0xFA);

        var scrim = ThemePalette.ParseHex("#8C000000");
        scrim.A.Should().Be(0x8C);
        scrim.R.Should().Be(0);
        ThemePalette.ParseHex("").A.Should().Be(255);
    }

    [Fact]
    public void ContrastRatio_Is_Symmetric_And_Bounded()
    {
        var first = ThemePalette.ContrastRatio("#000000", "#FFFFFF");
        var second = ThemePalette.ContrastRatio("#FFFFFF", "#000000");

        first.Should().BeApproximately(21, 0.01);
        second.Should().BeApproximately(first, 1e-9);
        ThemePalette.ContrastRatio("#777777", "#777777").Should().BeApproximately(1, 1e-9);
    }

    [Fact]
    public void Tokens_Are_Ordered_And_Positive()
    {
        UiTokens.Space1.Should().BeLessThan(UiTokens.Space2);
        UiTokens.Space2.Should().BeLessThan(UiTokens.Space3);
        UiTokens.Space3.Should().BeLessThan(UiTokens.Space4);
        UiTokens.Space4.Should().BeLessThan(UiTokens.Space5);
        UiTokens.Space5.Should().BeLessThan(UiTokens.Space6);

        UiTokens.RadiusSmall.Should().BeLessThan(UiTokens.RadiusMedium);
        UiTokens.RadiusMedium.Should().BeLessThan(UiTokens.RadiusLarge);
        UiTokens.RadiusLarge.Should().BeLessThan(UiTokens.RadiusSheet);
        UiTokens.FontMeta.Should().BeLessThan(UiTokens.FontBody);
        UiTokens.FontBody.Should().BeLessThan(UiTokens.FontTitle);
        UiTokens.FontTitle.Should().BeLessThan(UiTokens.FontDisplay);
        UiTokens.MotionFastMs.Should().BeLessThan(UiTokens.MotionBaseMs);
        UiTokens.MotionBaseMs.Should().BeLessThan(UiTokens.MotionEmphasizedMs);
        UiTokens.IconStroke.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Icon_Set_Covers_Every_Required_Surface()
    {
        var kinds = Enum.GetValues<AppIconKind>();
        kinds.Should().OnlyHaveUniqueItems();
        kinds.Should().Contain(new[]
        {
            AppIconKind.Mark,
            AppIconKind.Mic,
            AppIconKind.MicOff,
            AppIconKind.Waveform,
            AppIconKind.Settings,
            AppIconKind.Sliders,
            AppIconKind.History,
            AppIconKind.Keyboard,
            AppIconKind.Shield,
            AppIconKind.Screen,
            AppIconKind.Region,
            AppIconKind.Image,
            AppIconKind.Tray,
            AppIconKind.Send,
            AppIconKind.Stop,
            AppIconKind.Close,
            AppIconKind.Command,
        });
    }

    private static string[] PaletteHexValues(ThemeColors c)
    {
        return new[]
        {
            c.Canvas, c.Surface, c.SurfaceRaised, c.SurfaceHover, c.SurfaceSunken,
            c.TextPrimary, c.TextSecondary, c.TextMuted,
            c.BorderSubtle, c.BorderStrong,
            c.Accent, c.AccentHover, c.AccentPressed, c.AccentText,
            c.FocusRing, c.Scrim, c.HudSurface, c.HudBorder,
        };
    }
}
