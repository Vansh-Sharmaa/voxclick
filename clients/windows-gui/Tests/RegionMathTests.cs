using FluentAssertions;
using Windows.Graphics;
using Xunit;

namespace VoxClick.Windows.Tests;

public class RegionMathTests
{
    [Fact]
    public void DipStrokeToPhysicalBox_maps_dpi_and_multi_monitor_origin()
    {
        var bounds = new RectInt32(-1920, 0, 3840, 1080);
        var stroke = new[] { (100.0, 200.0), (200.0, 200.0), (200.0, 300.0), (100.0, 300.0) };

        var box = RegionMath.DipStrokeToPhysicalBox(stroke, bounds, scale: 1.5, minSizePx: 12, paddingPx: 8);

        box.Should().NotBeNull();
        box!.Value.X.Should().Be(-1920 + 150 - 8);
        box.Value.Y.Should().Be(300 - 8);
        box.Value.Width.Should().Be(150 + 16);
        box.Value.Height.Should().Be(150 + 16);
    }

    [Fact]
    public void DipStrokeToPhysicalBox_rejects_tiny_strokes()
    {
        var bounds = new RectInt32(0, 0, 1920, 1080);
        var tiny = new[] { (10.0, 10.0), (11.0, 10.0), (11.0, 11.0) };

        RegionMath.DipStrokeToPhysicalBox(tiny, bounds, scale: 1.0, minSizePx: 20, paddingPx: 0)
            .Should().BeNull();
    }

    [Fact]
    public void AreaCropController_attaches_only_while_active_and_clears_on_cancel_or_consume()
    {
        var bounds = new RectInt32(0, 0, 1920, 1080);
        var ctrl = new AreaCropController();

        ctrl.IsAreaModeActive.Should().BeFalse();
        ctrl.AttachCropIfActive(bounds).Should().BeNull();

        ctrl.SetRegion(new RectInt32(50, 60, 200, 120));
        ctrl.IsAreaModeActive.Should().BeTrue();
        ctrl.AttachCropIfActive(bounds).Should().Equal(50, 60, 200, 120);

        ctrl.Cancel();
        ctrl.IsAreaModeActive.Should().BeFalse();
        ctrl.AttachCropIfActive(bounds).Should().BeNull();

        ctrl.SetRegion(new RectInt32(10, 20, 100, 100));
        ctrl.ConsumeAfterSend();
        ctrl.IsAreaModeActive.Should().BeFalse();
        ctrl.AttachCropIfActive(bounds).Should().BeNull();
    }
}
