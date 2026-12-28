using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using VoxClick.Windows;
using Xunit;

namespace VoxClick.Windows.Tests;

public class BrainRuntimeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "voxclick-tests-" + Guid.NewGuid().ToString("N"));

    public BrainRuntimeTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private string Dir(params string[] parts)
    {
        var path = Path.Combine(_root, Path.Combine(parts));
        Directory.CreateDirectory(path);
        return path;
    }

    private string File(params string[] parts)
    {
        var path = Path.Combine(_root, Path.Combine(parts));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "");
        return path;
    }

    private static Func<string, string> NoEnvironment() => _ => null;

    [Fact]
    public void BundledPython_FindsThePythonBesideTheApp()
    {
        var gui = Dir("gui");
        var python = File("brain", "python", "python.exe");

        BrainRuntime.BundledPython(gui).Should().Be(Path.GetFullPath(python));
    }

    [Fact]
    public void BundledPython_IsNullInACheckout()
    {
        BrainRuntime.BundledPython(Dir("gui")).Should().BeNull();
    }

    [Fact]
    public void FindSourceRoot_WalksUpToTheCheckout()
    {
        File("src", "voxclick", "__init__.py");
        var deep = Dir("clients", "windows-gui", "bin", "publish");

        BrainRuntime.FindSourceRoot(deep).Should().Be(Path.GetFullPath(_root));
    }

    [Fact]
    public void FindSourceRoot_IsNullWithoutACheckout()
    {
        BrainRuntime.FindSourceRoot(Dir("somewhere")).Should().BeNull();
    }

    [Fact]
    public void Resolve_PrefersThePythonYouNamed()
    {
        var named = File("custom", "python.exe");
        var environment = new Dictionary<string, string> { [BrainRuntime.PythonVariable] = named };

        var runtime = BrainRuntime.Resolve(_root, _root, name => environment.GetValueOrDefault(name), (_, _) => true);

        runtime.Should().NotBeNull();
        runtime!.Python.Should().Be(Path.GetFullPath(named));
    }

    [Fact]
    public void Resolve_UsesTheBundledPythonWithTheCheckoutRoot()
    {
        File("src", "voxclick", "__init__.py");
        var gui = Dir("gui");
        var python = File("brain", "python", "python.exe");

        var runtime = BrainRuntime.Resolve(
            gui, gui, NoEnvironment(), (candidate, _) => candidate == Path.GetFullPath(python));

        runtime.Should().NotBeNull();
        runtime!.Python.Should().Be(Path.GetFullPath(python));
        runtime.ModuleRoot.Should().Be(Path.GetFullPath(_root));
    }

    [Fact]
    public void Resolve_UsesTheCheckoutVenvBeforePathPythons()
    {
        File("src", "voxclick", "__init__.py");
        var venvPython = File(".venv", "Scripts", "python.exe");
        var gui = Dir("gui");

        var runtime = BrainRuntime.Resolve(
            gui, gui, NoEnvironment(), (candidate, _) => candidate == Path.GetFullPath(venvPython) || candidate == "python");

        runtime.Should().NotBeNull();
        runtime!.Python.Should().Be(Path.GetFullPath(venvPython));
        runtime.ModuleRoot.Should().Be(Path.GetFullPath(_root));
    }

    [Fact]
    public void Resolve_SkipsAnUnusableVenvAndFallsBackToPath()
    {
        File("src", "voxclick", "__init__.py");
        File(".venv", "Scripts", "python.exe");
        var gui = Dir("gui");

        var runtime = BrainRuntime.Resolve(gui, gui, NoEnvironment(), (candidate, _) => candidate == "python3");

        runtime.Should().NotBeNull();
        runtime!.Python.Should().Be("python3");
    }

    [Fact]
    public void Resolve_SkipsPythonsThatCannotImportTheBrain()
    {
        var asked = new List<string>();

        var runtime = BrainRuntime.Resolve(_root, _root, NoEnvironment(), (candidate, _) =>
        {
            asked.Add(candidate);
            return candidate == "python3";
        });

        runtime.Should().NotBeNull();
        runtime!.Python.Should().Be("python3");
        asked.Should().Contain("python");
    }

    [Fact]
    public void Resolve_IsNullWhenNoPythonCanRunTheBrain()
    {
        BrainRuntime.Resolve(_root, _root, NoEnvironment(), (_, _) => false).Should().BeNull();
        BrainRuntime.NotFoundMessage().Should().Contain(BrainRuntime.PythonVariable);
    }

    [Fact]
    public void Arguments_QuoteTheProviderSpec()
    {
        var runtime = new BrainRuntimeInfo("python", null);

        runtime.Arguments("127.0.0.1", 8765, "openrouter:anthropic/claude-haiku-5.5")
            .Should().Be("-B -m voxclick.cli serve --host 127.0.0.1 --port 8765 --provider \"openrouter:anthropic/claude-haiku-5.5\"");
    }

    [Fact]
    public void Arguments_UseTheCheckoutAsWorkingDirectory()
    {
        new BrainRuntimeInfo(@"C:\brain\python\python.exe", null).WorkingDirectory.Should().Be(@"C:\brain\python");
        new BrainRuntimeInfo("python", @"C:\src\voxclick").WorkingDirectory.Should().Be(@"C:\src\voxclick");
    }
}

public class ProviderSpecTests
{
    [Fact]
    public void ProviderSpec_SendsTheVendorTheBrainKnows()
    {
        BrainLaunch.ProviderSpec("OpenRouter", "anthropic/claude-haiku-5.5")
            .Should().Be("openrouter:anthropic/claude-haiku-5.5");
        BrainLaunch.ProviderSpec("LM Studio", "local-model").Should().Be("lmstudio:local-model");
        BrainLaunch.ProviderSpec("Gemini", "gemini-3.1-flash-lite").Should().Be("gemini:gemini-3.1-flash-lite");
        BrainLaunch.ProviderSpec("Demo", "demo").Should().Be("fake:demo");
    }

    [Fact]
    public void ProviderSpec_KeepsAnUnknownProviderUsable()
    {
        BrainLaunch.ProviderSpec("Something New", "model-x").Should().Be("something new:model-x");
        BrainLaunch.ProviderSpec("OpenRouter", "").Should().Be("openrouter");
    }

    [Fact]
    public void ProviderForName_KnowsTheNamesTheAppShows()
    {
        BrainLaunch.ProviderForName("LM Studio")!.Vendor.Should().Be("lmstudio");
        BrainLaunch.ProviderForName("Google Gemini")!.Vendor.Should().Be("gemini");
        BrainLaunch.ProviderForName("Vercel AI Gateway")!.Vendor.Should().Be("vercel");
        BrainLaunch.ProviderForName(null).Should().BeNull();
    }

    [Fact]
    public void LiveProviderKeys_ReachTheBrain()
    {
        BrainLaunch.BrainKeyAccounts("openrouter", "gemini-live:gemini-2.5-flash-live")
            .Should().Contain("GEMINI_API_KEY");
    }
}
