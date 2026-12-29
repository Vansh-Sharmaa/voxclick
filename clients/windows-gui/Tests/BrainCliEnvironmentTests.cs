using System;
using System.Collections.Generic;
using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class BrainCliEnvironmentTests
{
    private static ModelEndpoint CustomEndpoint(string apiKey = "resolved-key") =>
        new ModelEndpoint(
            ModelProtocol.OpenAICompatible,
            "openai-compatible",
            "https://router.example/v1",
            apiKey,
            "vendor/model",
            RequiresApiKey: true,
            Label: "OpenAI-compatible (custom)");

    [Fact]
    public void BuildEnvironment_Carries_Resolved_Provider_Endpoint_And_Keys()
    {
        var endpoint = CustomEndpoint();
        var env = BrainCli.BuildEnvironment(
            endpoint,
            "OpenAI-compatible (custom)",
            new[] { "OPENAI_COMPATIBLE_API_KEY", "OPENAI_API_KEY" },
            account => account == "OPENAI_API_KEY" ? "openai-secret" : null,
            liteMode: true,
            learnSkillsAuto: false,
            fallbackProviders: "openai:gpt-6-luna",
            offlineProvider: "local",
            fastModel: "openai:gpt-6-luna");

        env["VOXCLICK_PROVIDER"].Should().Be("openai-compatible:vendor/model");
        env["VOXCLICK_OPENAI_COMPATIBLE_BASE_URL"].Should().Be("https://router.example/v1");
        env["OPENAI_COMPATIBLE_API_KEY"].Should().Be("resolved-key");
        env["OPENAI_API_KEY"].Should().Be("openai-secret");
        env["VOXCLICK_APP_KEYS"].Should().Be("OPENAI_COMPATIBLE_API_KEY,OPENAI_API_KEY");
        env["VOXCLICK_LITE_MODE"].Should().Be("1");
        env["VOXCLICK_LEARN_SKILLS_AUTO"].Should().Be("0");
        env["VOXCLICK_FALLBACK_PROVIDERS"].Should().Be("openai:gpt-6-luna");
        env["VOXCLICK_OFFLINE_PROVIDER"].Should().Be("local");
        env["VOXCLICK_FAST_MODEL"].Should().Be("openai:gpt-6-luna");
    }

    [Fact]
    public void BuildEnvironment_Falls_Back_To_Vendor_Key_Env_For_Unknown_Provider()
    {
        var env = BrainCli.BuildEnvironment(
            CustomEndpoint("resolved-key"),
            "Some Unlisted Provider",
            Array.Empty<string>(),
            null,
            liteMode: false,
            learnSkillsAuto: false,
            fallbackProviders: null,
            offlineProvider: null,
            fastModel: null);

        env["OPENAI_COMPATIBLE_API_KEY"].Should().Be("resolved-key");
        env["VOXCLICK_FALLBACK_PROVIDERS"].Should().BeEmpty();
        env["VOXCLICK_FAST_MODEL"].Should().BeEmpty();
    }

    [Fact]
    public void ApplyEnvironment_Writes_Provider_Vars_And_Overrides_Parent()
    {
        var target = new System.Collections.Specialized.StringDictionary
        {
            ["OPENAI_COMPATIBLE_API_KEY"] = "stale-key",
            ["KEEP_ME"] = "1",
        };
        BrainCli.ApplyEnvironment(target, new Dictionary<string, string>
        {
            ["OPENAI_COMPATIBLE_API_KEY"] = "new-key",
            ["VOXCLICK_PROVIDER"] = "openai-compatible:vendor/model",
        });

        target["OPENAI_COMPATIBLE_API_KEY"].Should().Be("new-key");
        target["VOXCLICK_PROVIDER"].Should().Be("openai-compatible:vendor/model");
        target["KEEP_ME"].Should().Be("1");
    }
}
