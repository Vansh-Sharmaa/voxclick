using System.IO;
using System.Linq;
using FluentAssertions;
using Xunit;

namespace Freefall.Windows.Tests;

public class AppCatalogTests
{
    [Fact]
    public void Apps_lists_shortcuts_and_drops_duplicates_and_uninstallers()
    {
        var root = Directory.CreateTempSubdirectory("vox-apps-");
        var sub = Directory.CreateDirectory(Path.Combine(root.FullName, "Tools"));
        File.WriteAllText(Path.Combine(root.FullName, "Browser.lnk"), "");
        File.WriteAllText(Path.Combine(sub.FullName, "Notes.url"), "");
        File.WriteAllText(Path.Combine(root.FullName, "readme.txt"), "");
        File.WriteAllText(Path.Combine(root.FullName, "Uninstall Tool.lnk"), "");

        try
        {
            var apps = AppCatalog.Apps(new[] { root.FullName, root.FullName });
            // De-duplicated across roots by name; the duplicate root is the same folder.
            apps.Select(a => a.Name).Should().Equal("Browser", "Notes");
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void Apps_skips_missing_roots_without_failing()
    {
        AppCatalog.Apps(new[] { Path.Combine(Path.GetTempPath(), "does-not-exist-" + System.Guid.NewGuid()) })
            .Should().BeEmpty();
    }

    [Fact]
    public void Filter_matches_case_insensitively_and_keeps_everything_when_empty()
    {
        var apps = new[]
        {
            new AppCatalog.InstalledApp("Visual Studio Code", "a.lnk"),
            new AppCatalog.InstalledApp("Notepad", "b.lnk"),
        };
        AppCatalog.Filter(apps, "code").Should().ContainSingle().Which.Name.Should().Be("Visual Studio Code");
        AppCatalog.Filter(apps, "").Should().HaveCount(2);
        AppCatalog.Filter(apps, "zzz").Should().BeEmpty();
    }
}
