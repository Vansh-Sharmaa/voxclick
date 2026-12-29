using System;
using System.IO;
using FluentAssertions;
using VoxClick.Windows.UI;
using Xunit;

namespace VoxClick.Windows.Tests;

public class WorkspaceLayoutPersistenceTests
{
    [Fact]
    public void WriteLayout_RoundTrips_CamelCase_Json()
    {
        var dir = Path.Combine(Path.GetTempPath(), "voxclick-layout-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "workspace-layout.json");
        try
        {
            var layout = new WorkspaceWindow.WorkspaceLayout
            {
                SidebarWidth = 300,
                DocumentWidth = 640,
                SidebarOpen = false,
                RightPaneOpen = true,
            };
            WorkspaceWindow.WriteLayout(path, layout);

            var json = File.ReadAllText(path);
            json.Should().Contain("\"sidebarWidth\": 300");
            json.Should().Contain("\"documentWidth\": 640");
            json.Should().Contain("\"sidebarOpen\": false");
            json.Should().Contain("\"rightPaneOpen\": true");
            File.Exists(path + ".tmp").Should().BeFalse();

            var loaded = WorkspaceWindow.ReadLayout(path);
            loaded.Should().NotBeNull();
            loaded!.SidebarWidth.Should().Be(300);
            loaded.DocumentWidth.Should().Be(640);
            loaded.SidebarOpen.Should().BeFalse();
            loaded.RightPaneOpen.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SanitizeLayout_Clamps_Widths_And_Handles_Invalid_Numbers()
    {
        var wide = WorkspaceWindow.SanitizeLayout(new WorkspaceWindow.WorkspaceLayout
        {
            SidebarWidth = 9999,
            DocumentWidth = 10,
        });
        wide.SidebarWidth.Should().Be(380);
        wide.DocumentWidth.Should().Be(320);

        var tiny = WorkspaceWindow.SanitizeLayout(new WorkspaceWindow.WorkspaceLayout
        {
            SidebarWidth = 1,
            DocumentWidth = 9999,
        });
        tiny.SidebarWidth.Should().Be(180);
        tiny.DocumentWidth.Should().Be(760);

        var nan = WorkspaceWindow.SanitizeLayout(new WorkspaceWindow.WorkspaceLayout
        {
            SidebarWidth = double.NaN,
            DocumentWidth = double.PositiveInfinity,
        });
        nan.SidebarWidth.Should().Be(180);
        nan.DocumentWidth.Should().Be(320);
    }

    [Fact]
    public void Jobs_And_Lessons_Point_At_Python_Data_Directory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("VOXCLICK_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
            AppPaths.PythonDataDirectory.Should().Be(Path.GetFullPath(overrideDir));
        else
            AppPaths.PythonDataDirectory.Should().Be(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".voxclick"));

        AppPaths.JobsDirectory.Should().Be(Path.Combine(AppPaths.PythonDataDirectory, "jobs"));
        AppPaths.LessonsDirectory.Should().Be(Path.Combine(AppPaths.PythonDataDirectory, "lessons"));
    }

    [Fact]
    public void ReadLayout_Missing_Or_Corrupt_Returns_Null()
    {
        var dir = Path.Combine(Path.GetTempPath(), "voxclick-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            WorkspaceWindow.ReadLayout(Path.Combine(dir, "missing.json")).Should().BeNull();
            var bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{ not valid json");
            WorkspaceWindow.ReadLayout(bad).Should().BeNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
