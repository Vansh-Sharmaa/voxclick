using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;
using Freefall.Windows.UI;

namespace Freefall.Windows.Tests;

public class BrandIconTests
{
    [Fact]
    public void Tray_Ink_Flips_For_Light_And_Dark_Taskbars()
    {
        var onLight = AppIconArt.InkForTaskbar(true);
        var onDark = AppIconArt.InkForTaskbar(false);
        var inverseOnLight = AppIconArt.InverseInkForTaskbar(true);
        var inverseOnDark = AppIconArt.InverseInkForTaskbar(false);

        Luminance(onLight).Should().BeLessThan(0.05);
        Luminance(onDark).Should().BeGreaterThan(0.9);
        Luminance(inverseOnLight).Should().BeGreaterThan(0.9);
        Luminance(inverseOnDark).Should().BeLessThan(0.05);

        IsNeutral(onLight).Should().BeTrue();
        IsNeutral(onDark).Should().BeTrue();
    }

    [Theory]
    [InlineData(AppIconState.Idle)]
    [InlineData(AppIconState.Active)]
    [InlineData(AppIconState.Error)]
    public void Tray_States_Render_Monochrome_Art_On_Both_Taskbars(AppIconState state)
    {
        foreach (var lightTaskbar in new[] { false, true })
        {
            foreach (var size in new[] { 16, 32 })
            {
                using var bitmap = AppIconArt.RenderTrayBitmap(state, lightTaskbar, size);
                bitmap.Width.Should().Be(size);
                bitmap.Height.Should().Be(size);

                var opaque = 0;
                for (var y = 0; y < size; y++)
                {
                    for (var x = 0; x < size; x++)
                    {
                        var pixel = bitmap.GetPixel(x, y);
                        if (pixel.A == 0) continue;
                        opaque++;
                        if (pixel.A < 128) continue;
                        IsNeutral(pixel).Should().BeTrue(
                            $"{state} at {size}px should stay neutral, got {pixel}");
                    }
                }

                opaque.Should().BeGreaterThan(size / 2);
            }
        }
    }

    [Fact]
    public void Tray_States_Are_Visually_Distinct()
    {
        using var idle = AppIconArt.RenderTrayBitmap(AppIconState.Idle, false, 32);
        using var active = AppIconArt.RenderTrayBitmap(AppIconState.Active, false, 32);
        using var error = AppIconArt.RenderTrayBitmap(AppIconState.Error, false, 32);

        CountOpaque(active).Should().BeGreaterThan(CountOpaque(error));
        CountOpaque(error).Should().BeGreaterThan(CountOpaque(idle));
        BitmapsDiffer(idle, active).Should().BeTrue();
        BitmapsDiffer(idle, error).Should().BeTrue();
        BitmapsDiffer(active, error).Should().BeTrue();
    }

    [Fact]
    public void Tray_Icon_Data_Is_A_Valid_MultiSize_Ico()
    {
        var bytes = AppIconArt.BuildTrayIconData(AppIconState.Idle, false);

        ReadUInt16(bytes, 0).Should().Be(0);
        ReadUInt16(bytes, 2).Should().Be(1);
        var count = ReadUInt16(bytes, 4);
        count.Should().BeGreaterThanOrEqualTo(6);

        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var entry = 6 + i * 16;
            var width = bytes[entry] == 0 ? 256 : bytes[entry];
            var height = bytes[entry + 1] == 0 ? 256 : bytes[entry + 1];
            width.Should().Be(height);
            sizes.Add(width);
            var length = ReadUInt32(bytes, entry + 8);
            var offset = ReadUInt32(bytes, entry + 12);
            offset.Should().BeGreaterThanOrEqualTo((uint)(6 + count * 16));
            (offset + length).Should().BeLessThanOrEqualTo((uint)bytes.Length);
        }

        sizes.Should().Contain(new[] { 16, 20, 24, 32, 48, 64 });

        using var stream = new MemoryStream(bytes);
        using var icon = new Icon(stream, new Size(16, 16));
        icon.Width.Should().Be(16);
        icon.Height.Should().Be(16);
        icon.Handle.Should().NotBe(IntPtr.Zero);
    }

    [Fact]
    public void App_Icon_Asset_Has_All_Standard_Sizes_And_Stays_Monochrome()
    {
        var path = RepoFile("Assets/VoxClick.ico");
        File.Exists(path).Should().BeTrue();

        var bytes = File.ReadAllBytes(path);
        ReadUInt16(bytes, 0).Should().Be(0);
        ReadUInt16(bytes, 2).Should().Be(1);
        var count = ReadUInt16(bytes, 4);

        var sizes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var entry = 6 + i * 16;
            var width = bytes[entry] == 0 ? 256 : bytes[entry];
            var height = bytes[entry + 1] == 0 ? 256 : bytes[entry + 1];
            width.Should().Be(height);
            sizes.Add(width);

            var length = ReadUInt32(bytes, entry + 8);
            var offset = ReadUInt32(bytes, entry + 12);
            (offset + length).Should().BeLessThanOrEqualTo((uint)bytes.Length);
        }

        sizes.Should().Contain(new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 });

        using var icon = new Icon(path, new Size(32, 32));
        icon.Width.Should().Be(32);
        using var bitmap = icon.ToBitmap();
        bitmap.Width.Should().Be(32);
        bitmap.Height.Should().Be(32);

        var opaque = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.A == 0) continue;
                opaque++;
                if (pixel.A < 128) continue;
                IsNeutral(pixel).Should().BeTrue($"app icon pixel {pixel} at {x},{y} should stay neutral");
            }
        }
        opaque.Should().BeGreaterThan(200);
    }

    private static bool BitmapsDiffer(Bitmap a, Bitmap b)
    {
        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return true;
            }
        }
        return false;
    }

    private static int CountOpaque(Bitmap bitmap)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).A > 0) count++;
            }
        }
        return count;
    }

    private static bool IsNeutral(Color color)
    {
        return Math.Abs(color.R - color.G) <= 4 && Math.Abs(color.G - color.B) <= 10;
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var s = value / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static int ReadUInt16(byte[] bytes, int offset) =>
        bytes[offset] | (bytes[offset + 1] << 8);

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));

    private static string RepoFile(string relative, [CallerFilePath] string sourceFile = "")
    {
        var testsDir = Path.GetDirectoryName(sourceFile)!;
        return Path.GetFullPath(Path.Combine(testsDir, "..", relative));
    }
}
