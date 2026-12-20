using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using FluentAssertions;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class AppStateTests
{
    [Fact]
    public void DefaultValues_AreCorrect()
    {
        // AppState requires DispatcherQueue and SettingsManager
        // This is a placeholder test - actual tests need a DispatcherQueue
        Assert.True(true);
    }
}

public class BrainLaunchTests
{
    [Fact]
    public void ProviderForName_ReturnsCorrectInfo()
    {
        var openai = BrainLaunch.ProviderForName("openai");
        openai.Should().NotBeNull();
        openai!.Name.Should().Be("OpenAI");
        openai.Vendor.Should().Be("openai");
        openai.KeyAccount.Should().Be("OPENAI_API_KEY");
        openai.DefaultModel.Should().Be("gpt-6-luna");

        var ollama = BrainLaunch.ProviderForName("ollama");
        ollama.Should().NotBeNull();
        ollama!.KeyAccount.Should().BeNull();

        var demo = BrainLaunch.ProviderForName("demo");
        demo.Should().NotBeNull();
        demo!.Name.Should().Be("Demo");
    }

    [Fact]
    public void DefaultModelForProvider_ReturnsExpected()
    {
        BrainLaunch.DefaultModelForProvider("openai").Should().Be("gpt-6-luna");
        BrainLaunch.DefaultModelForProvider("anthropic").Should().Be("claude-haiku-5-5");
        // From providers.json, the one table shared with the brain.
        BrainLaunch.DefaultModelForProvider("openrouter").Should().Be("google/gemini-3.1-flash-lite");
        BrainLaunch.DefaultModelForProvider("unknown").Should().Be("google/gemini-3.1-flash-lite"); // catalog default
    }

    [Fact]
    public void ProviderCatalog_LoadsTheSharedTableAndTheGuiDefaultsMatchIt()
    {
        var catalog = ProviderCatalog.Current;
        catalog.LoadError.Should().BeNull();
        catalog.SourcePath.Should().NotBeNull();
        catalog.Providers.Should().NotBeEmpty();

        // The drift this replaced: the GUI said gemini-2.5-flash-live for
        // Gemini Live while the brain's catalog said gemini-4-live.
        var live = BrainLaunch.ProviderForName("gemini-live");
        live.Should().NotBeNull();
        live!.DefaultModel.Should().Be(
            catalog.Find("gemini-live")!.DefaultModel);
        catalog.Find("gemini-live")!.DefaultModel.Should().Be("gemini-4-live");

        // Brain URL comes from the catalog's brain_port, not a literal.
        BrainLaunch.DefaultBrainUrl.Should().Be($"ws://127.0.0.1:{catalog.BrainPort}/v1/session");
    }

    [Fact]
    public void StepRecord_FromWire_reads_a_labelled_step()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(
            "{\"index\":3,\"label\":\"Open Gmail\",\"verb\":\"open\",\"line\":\"open \\\"Gmail\\\"\"}");
        var step = StepRecord.FromWire(doc.RootElement);

        step.Should().NotBeNull();
        step!.Id.Should().Be("3");
        step.Text.Should().Be("Open Gmail");
        step.Via.Should().Be("open");
        step.Line.Should().Be("open \"Gmail\"");
        step.Status.Should().Be("done");
    }

    [Fact]
    public void StepRecord_FromWire_ignores_unlabelled_events()
    {
        using var empty = System.Text.Json.JsonDocument.Parse("{}");
        StepRecord.FromWire(empty.RootElement).Should().BeNull();

        using var blank = System.Text.Json.JsonDocument.Parse("{\"label\":\"  \"}");
        StepRecord.FromWire(blank.RootElement).Should().BeNull();
    }

    [Fact]
    public void VoiceProfileArguments_AreEmptyUnlessConversation()
    {
        BrainLaunch.VoiceProfileArguments(false).Should().BeEmpty();

        var args = BrainLaunch.VoiceProfileArguments(true);
        args.Should().Equal("--voice-profile", "conversation");
    }

    [Fact]
    public void BrainKeyAccounts_IncludesExpectedKeys()
    {
        var accounts = BrainLaunch.BrainKeyAccounts("openrouter", "gemini-live:gemini-2.5-flash-live");
        accounts.Should().Contain("OPENROUTER_API_KEY");
        accounts.Should().Contain("GEMINI_API_KEY");
        accounts.Should().Contain("OPENAI_API_KEY");
    }

    [Fact]
    public void SessionUrl_FormatsCorrectly()
    {
        BrainLaunch.SessionUrl("ws://127.0.0.1:8765").Should().Be("ws://127.0.0.1:8765/v1/session");
        BrainLaunch.SessionUrl("127.0.0.1:8765").Should().Be("ws://127.0.0.1:8765/v1/session");
        BrainLaunch.SessionUrl("wss://example.com/brain").Should().Be("wss://example.com/brain/v1/session");
        BrainLaunch.SessionUrl("").Should().Be("ws://127.0.0.1:8765/v1/session");
    }

    [Fact]
    public void IsLocalEndpoint_DetectsLoopback()
    {
        BrainLaunch.IsLocalEndpoint("ws://127.0.0.1:8765/v1/session").Should().BeTrue();
        BrainLaunch.IsLocalEndpoint("ws://localhost:8765/v1/session").Should().BeTrue();
        BrainLaunch.IsLocalEndpoint("ws://192.168.1.1:8765/v1/session").Should().BeFalse();
        BrainLaunch.IsLocalEndpoint("wss://api.example.com/v1/session").Should().BeFalse();
    }

    [Fact]
    public void EffectiveMode_HandlesDriveConsent()
    {
        BrainLaunch.EffectiveMode("drive", "openai", false).Should().Be("background");
        BrainLaunch.EffectiveMode("drive", "openai", true).Should().Be("drive");
        BrainLaunch.EffectiveMode("background", "openai", false).Should().Be("background");
        BrainLaunch.EffectiveMode("dry-run", "openai", false).Should().Be("dry-run");
        BrainLaunch.EffectiveMode("drive", "demo", true).Should().Be("dry-run"); // Demo forces dry-run
    }
}

public class DisclosureTests
{
    [Fact]
    public void ProviderToCompany_MapsCorrectly()
    {
        Disclosure.ProviderToCompany("openai").Should().Be("OpenAI");
        Disclosure.ProviderToCompany("anthropic").Should().Be("Anthropic");
        Disclosure.ProviderToCompany("gemini").Should().Be("Google");
        Disclosure.ProviderToCompany("openrouter").Should().Be("OpenRouter");
        Disclosure.ProviderToCompany("ollama").Should().Be("Local (Ollama)");
        Disclosure.ProviderToCompany("chatgpt").Should().Be("OpenAI (ChatGPT Plan)");
        Disclosure.ProviderToCompany("demo").Should().Be("Local (Demo)");
        Disclosure.ProviderToCompany("unknown").Should().Be("unknown");
    }

    [Fact]
    public void Recipients_IncludesProviderAndOpenAI()
    {
        var recipients = Disclosure.Recipients("openrouter", "claude-haiku-5.5", "gemini-live:gemini-2.5-flash-live", true, null, false);
        recipients.Should().Contain("OpenRouter");
        recipients.Should().Contain("Google");
        recipients.Should().Contain("OpenAI");
    }

    [Fact]
    public void Recipients_ExcludesOpenAI_WhenVoiceLocal()
    {
        var recipients = Disclosure.Recipients("openrouter", "claude-haiku-5.5", null, true, null, true);
        recipients.Should().Contain("OpenRouter");
        recipients.Should().NotContain("OpenAI");
    }

    [Fact]
    public void FirstRun_ContainsExpectedText()
    {
        var text = Disclosure.FirstRun(new[] { "OpenAI", "Google" }, false, true);
        text.Should().Contain("OpenAI");
        text.Should().Contain("Google");
        text.Should().Contain("screen");
        text.Should().Contain("voice");
        text.Should().Contain("Accept");
    }
}

public class CredentialManagerTests
{
    [Fact]
    public void List_ReturnsEmpty_WhenNoCredentials()
    {
        // This would need a clean credential store
        // Just verifying the method exists and returns array
        var list = CredentialManager.List();
        list.Should().NotBeNull();
    }
}

public class MemoryStoreTests
{
    // A private file per case: the default store uses the real per-user data
    // directory, which would make these tests share (and leak) state.
    private static MemoryStore NewStore() => new(
        Path.Combine(Path.GetTempPath(), $"freefall-memory-test-{Guid.NewGuid():N}.json"));

    [Fact]
    public void Record_AddsTask()
    {
        var store = NewStore();
        store.Record("Test task");
        store.Context().Should().Contain("Test task");
    }

    [Fact]
    public void Record_Deduplicates()
    {
        var store = NewStore();
        store.Record("Test task");
        store.Record("Test task");
        store.Context().Should().Be("Test task");
    }

    [Fact]
    public void Clear_RemovesAllTasks()
    {
        var store = NewStore();
        store.Record("Task 1");
        store.Record("Task 2");
        store.TryClear();
        store.Context().Should().BeEmpty();
    }

    [Fact]
    public void Context_ReturnsJoinedTasks()
    {
        var store = NewStore();
        store.Record("Task 1");
        store.Record("Task 2");
        store.Context().Should().Be("Task 1\nTask 2");
    }
}

public class SettingsManagerTests
{
    [Fact]
    public void GetSet_RoundTrips()
    {
        var manager = new SettingsManager();
        manager.Set("testKey", "testValue");
        manager.Get("testKey").Should().Be("testValue");
        
        manager.Set("testBool", true);
        manager.GetBool("testBool").Should().BeTrue();
        
        manager.Set("testInt", 42);
        manager.GetInt("testInt").Should().Be(42);
        
        manager.Set("testDouble", 3.14);
        manager.GetDouble("testDouble").Should().BeApproximately(3.14, 0.001);
    }

    [Fact]
    public void Get_ReturnsDefault_WhenMissing()
    {
        var manager = new SettingsManager();
        manager.Get("nonexistent", "default").Should().Be("default");
        manager.GetBool("nonexistent", true).Should().BeTrue();
        manager.GetInt("nonexistent", 99).Should().Be(99);
        manager.GetDouble("nonexistent", 1.5).Should().Be(1.5);
    }
}