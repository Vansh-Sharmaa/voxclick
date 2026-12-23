using System;
using System.IO;
using FluentAssertions;
using VoxClick.Windows;
using Xunit;

namespace VoxClick.Windows.Tests;

public class FeatureUpgradeTests
{
    [Fact]
    public void SettingsManager_persists_fallback_and_offline_providers_round_trip()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"voxclick-fallback-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsManager(tempFile);
            settings.Get("fallbackProviders", "").Should().BeEmpty();
            settings.Get("offlineProvider", "").Should().BeEmpty();

            settings.Set("fallbackProviders", "anthropic:claude-sonnet-4-5, ollama:qwen3:8b");
            settings.Set("offlineProvider", "ollama:qwen3:8b");

            var reloaded = new SettingsManager(tempFile);
            reloaded.Get("fallbackProviders", "").Should().Be("anthropic:claude-sonnet-4-5, ollama:qwen3:8b");
            reloaded.Get("offlineProvider", "").Should().Be("ollama:qwen3:8b");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void ConfirmPrompt_carries_optional_scope_metadata()
    {
        var prompt = new ConfirmPrompt(
            "c1",
            "Run MCP tool github.create_issue",
            15,
            scopeKey: "mcp_tool:github.create_issue",
            scopeLabel: "MCP tool github.create_issue");

        prompt.ScopeKey.Should().Be("mcp_tool:github.create_issue");
        prompt.ScopeLabel.Should().Be("MCP tool github.create_issue");
    }

    [Fact]
    public void Accessibility_helpers_and_accelerators_are_wired_in_ui_sources()
    {
        var root = BrainRuntime.FindSourceRoot(AppContext.BaseDirectory);
        root.Should().NotBeNull();
        var src = Path.Combine(root!, "clients", "windows-gui", "src");

        var uikit = File.ReadAllText(Path.Combine(src, "UiKit.cs"));
        uikit.Should().Contain("AutomationProperties.SetName");
        uikit.Should().Contain("AutomationProperties.SetLiveSetting");
        uikit.Should().Contain("AddEscapeAccelerator");

        var settings = File.ReadAllText(Path.Combine(src, "SettingsWindow.cs"));
        settings.Should().Contain("AddEscapeAccelerator(root, Close)");
        settings.Should().Contain("AutomationProperties.SetName(button, label)");

        var today = File.ReadAllText(Path.Combine(src, "TodayWindow.cs"));
        today.Should().Contain("AddEscapeAccelerator(scroll, Close)");

        var commandBox = File.ReadAllText(Path.Combine(src, "CommandBoxWindow.cs"));
        commandBox.Should().Contain("AutomationProperties.SetName(_inputBox");
        commandBox.Should().Contain("AutomationProperties.SetName(_micButton");
        commandBox.Should().Contain("settingsButton.KeyboardAccelerators.Add");
    }
}
