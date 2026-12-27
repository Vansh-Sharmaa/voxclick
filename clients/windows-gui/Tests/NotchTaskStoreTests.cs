using System;
using System.IO;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class NotchTaskStoreTests
{
    [Fact]
    public void Save_And_Load_RoundTrips_State_And_Clamps_Opacity()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voxclick-notch-{Guid.NewGuid():N}.json");
        try
        {
            var data = new NotchStateData
            {
                OpacityPercent = 12,
                HorizontalOffsetDip = 120,
                CoreMode = "Dictate",
            };
            data.Tasks.Add(new NotchTaskItem { Title = "Test task", Done = true });

            NotchTaskStore.Save(data, path);
            var loaded = NotchTaskStore.Load(path);

            loaded.OpacityPercent.Should().Be(30);
            loaded.HorizontalOffsetDip.Should().Be(120);
            loaded.CoreMode.Should().Be("Dictate");
            loaded.Tasks.Should().ContainSingle(t => t.Title == "Test task" && t.Done);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }
}
