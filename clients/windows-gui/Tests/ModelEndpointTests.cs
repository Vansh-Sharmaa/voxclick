using System;
using System.Collections.Generic;
using System.Text.Json;
using Xunit;
using FluentAssertions;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class ModelEndpointTests
{
    private static ModelEndpoint Resolve(
        string? provider, string? model, string? baseUrl,
        Dictionary<string, string>? secrets = null,
        Dictionary<string, string>? env = null) =>
        ModelEndpoints.Resolve(provider, model, baseUrl, "",
            a => secrets != null && secrets.TryGetValue(a, out var v) ? v : null,
            n => env != null && env.TryGetValue(n, out var v) ? v : null);

    [Fact]
    public void NineRouterPreset_ResolvesDefaultLocalEndpoint()
    {
        var ep = Resolve("9Router (OpenAI-compatible)", "oc-gpt", "");
        ep.Protocol.Should().Be(ModelProtocol.OpenAICompatible);
        ep.Vendor.Should().Be("openai-compatible");
        ep.BaseUrl.Should().Be("http://localhost:20128/v1");
        ep.Model.Should().Be("oc-gpt");
        ep.RequiresApiKey.Should().BeFalse();
        ep.Usable.Should().BeTrue();
    }

    [Fact]
    public void CustomBaseUrl_WinsOverPreset_AndIsNormalized()
    {
        var ep = Resolve("9Router (OpenAI-compatible)", "m", "http://localhost:20128/v1/chat/completions/");
        ep.BaseUrl.Should().Be("http://localhost:20128/v1");
    }

    [Fact]
    public void EnvOverrides_Settings()
    {
        var ep = Resolve("Google Gemini", "gemini-3.1-flash-lite", "",
            env: new Dictionary<string, string>
            {
                ["VOXCLICK_PROVIDER"] = "9Router (OpenAI-compatible)",
                ["VOXCLICK_BASE_URL"] = "http://localhost:9999/v1",
                ["VOXCLICK_MODEL"] = "env-model",
                ["VOXCLICK_API_KEY"] = "env-key",
            });
        ep.Protocol.Should().Be(ModelProtocol.OpenAICompatible);
        ep.BaseUrl.Should().Be("http://localhost:9999/v1");
        ep.Model.Should().Be("env-model");
        ep.ApiKey.Should().Be("env-key");
    }

    [Fact]
    public void PerProviderSecret_IsUsed()
    {
        var ep = Resolve("OpenAI-compatible (custom)", "m", "http://h:1/v1",
            secrets: new Dictionary<string, string> { ["OPENAI_COMPATIBLE_API_KEY"] = "sk-router" });
        ep.ApiKey.Should().Be("sk-router");
    }

    [Fact]
    public void GeminiDefault_KeepsFlashLitePin_AndRequiresKey()
    {
        var ep = Resolve("Google Gemini", "", "");
        ep.Protocol.Should().Be(ModelProtocol.Gemini);
        ep.Model.Should().Be(AppState.FastVisionModel);
        ep.RequiresApiKey.Should().BeTrue();
        ep.Usable.Should().BeFalse();
    }

    [Fact]
    public void MissingModel_IsUnusable_WithReason()
    {
        var ep = Resolve("9Router (OpenAI-compatible)", "", "");
        ep.Usable.Should().BeFalse();
        ep.UnusableReason.Should().Contain("No model");
    }

    [Fact]
    public void ToOpenAIChatPayload_TranslatesSystemImageAudioAndGenConfig()
    {
        var ep = Resolve("9Router (OpenAI-compatible)", "oc-gpt", "");
        var gemini = """
            {"systemInstruction":{"parts":[{"text":"SYS"}]},
             "contents":[{"role":"user","parts":[
               {"text":"hello"},
               {"inlineData":{"mimeType":"image/jpeg","data":"IMG"}},
               {"inlineData":{"mimeType":"audio/wav","data":"AUD"}}]}],
             "generationConfig":{"responseMimeType":"application/json","temperature":0.1,"maxOutputTokens":260}}
            """;
        var json = ModelEndpoints.ToOpenAIChatPayload(ep, gemini);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("model").GetString().Should().Be("oc-gpt");
        root.GetProperty("max_tokens").GetInt32().Should().Be(260);
        root.GetProperty("response_format").GetProperty("type").GetString().Should().Be("json_object");
        root.GetProperty("reasoning_effort").GetString().Should().Be("none");
        var messages = root.GetProperty("messages");
        messages[0].GetProperty("role").GetString().Should().Be("system");
        messages[0].GetProperty("content").GetString().Should().Be("SYS");
        var parts = messages[1].GetProperty("content");
        parts[0].GetProperty("type").GetString().Should().Be("text");
        parts[1].GetProperty("type").GetString().Should().Be("image_url");
        parts[1].GetProperty("image_url").GetProperty("url").GetString()
            .Should().Be("data:image/jpeg;base64,IMG");
        parts[2].GetProperty("type").GetString().Should().Be("input_audio");
        parts[2].GetProperty("input_audio").GetProperty("format").GetString().Should().Be("wav");
    }

    [Fact]
    public void ToOpenAIChatPayload_OllamaOmitsResponseFormat()
    {
        var ep = Resolve("Ollama (Local)", "llama3.1", "");
        var json = ModelEndpoints.ToOpenAIChatPayload(ep,
            """{"contents":[{"role":"user","parts":[{"text":"hi"}]}],"generationConfig":{"responseMimeType":"application/json"}}""");
        json.Should().NotContain("response_format");
        json.Should().NotContain("reasoning_effort");
    }

    [Fact]
    public void ToOpenAIChatPayload_ReasoningControl_RequiresStructuredCallAndCapability()
    {
        var ep = Resolve("9Router (OpenAI-compatible)", "oc-gpt", "");
        var jsonRequest = """{"contents":[{"role":"user","parts":[{"text":"hi"}]}],"generationConfig":{"responseMimeType":"application/json"}}""";
        var plainRequest = """{"contents":[{"role":"user","parts":[{"text":"hi"}]}]}""";

        ModelEndpoints.ToOpenAIChatPayload(ep, jsonRequest).Should().Contain("\"reasoning_effort\":\"none\"");
        ModelEndpoints.ToOpenAIChatPayload(ep, jsonRequest, suppressReasoning: false)
            .Should().NotContain("reasoning_effort");
        ModelEndpoints.ToOpenAIChatPayload(ep, plainRequest).Should().NotContain("reasoning_effort");

        ModelEndpoints.SupportsReasoningEffort(ep).Should().BeTrue();
        var nonReasoningOpenAi = new ModelEndpoint(
            ModelProtocol.OpenAICompatible, "openai", "https://api.openai.com/v1", "k", "gpt-4o", true, "OpenAI");
        ModelEndpoints.SupportsReasoningEffort(nonReasoningOpenAi).Should().BeFalse();
    }

    [Theory]
    [InlineData("{\"ok\":true}", "{\"ok\":true}")]
    [InlineData("```json\n{\"ok\":true}\n```", "{\"ok\":true}")]
    [InlineData("```\n[1,2,3]\n```", "[1,2,3]")]
    [InlineData("private chain of thought", "")]
    [InlineData("Thinking...\n{\"ok\":true}", "")]
    [InlineData("{broken", "")]
    public void SalvageStandaloneJson_OnlyAcceptsPureJson(string reasoning, string expected)
    {
        ModelEndpoints.SalvageStandaloneJson(reasoning).Should().Be(expected);
    }

    [Fact]
    public void ParseModels_ReadsVisionCapabilities()
    {
        var models = ModelEndpoints.ParseModels("""
            {"data":[
              {"id":"oc-gpt","capabilities":{"vision":true,"audioInput":true}},
              {"id":"text-only","capabilities":{"vision":false}},
              {"id":"plain"}]}
            """);
        models.Should().HaveCount(3);
        models[0].Vision.Should().BeTrue();
        models[0].AudioInput.Should().BeTrue();
        models[1].Vision.Should().BeFalse();
        models[2].Vision.Should().BeFalse();
    }

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("{\"a\":1}", "{\"a\":1}")]
    [InlineData("```\n{\"a\":1}\n```", "{\"a\":1}")]
    public void StripCodeFence_RemovesFences(string input, string expected)
    {
        ModelEndpoints.StripCodeFence(input).Should().Be(expected);
    }

    [Fact]
    public void BrainLaunch_NineRouterProviderInfo()
    {
        var info = BrainLaunch.ProviderForName("9Router (OpenAI-compatible)");
        info.Should().NotBeNull();
        info!.Vendor.Should().Be("openai-compatible");
        info.KeyAccount.Should().Be("OPENAI_COMPATIBLE_API_KEY");
        info.DefaultBaseUrl.Should().Be("http://localhost:20128/v1");
        BrainLaunch.ProviderSpec("9Router (OpenAI-compatible)", "oc-gpt")
            .Should().Be("openai-compatible:oc-gpt");
        BrainLaunch.BrainKeyAccounts("9Router (OpenAI-compatible)", "")
            .Should().Contain("OPENAI_COMPATIBLE_API_KEY");
    }

    [Fact]
    public void OpenCodeZen_RequiresOwnKey_UsesModernEndpointAndDefaultModel()
    {
        var ep = Resolve("OpenCode Zen", "", "");
        ep.Protocol.Should().Be(ModelProtocol.OpenAICompatible);
        ep.Vendor.Should().Be("opencode");
        ep.BaseUrl.Should().Be("https://opencode.ai/inference/openai/v1");
        ep.Model.Should().Be("mimo-v2.6-flash-free");
        ep.RequiresApiKey.Should().BeTrue();
        ep.Usable.Should().BeFalse();
        ep.UnusableReason.Should().Contain("API key");

        var keyed = Resolve("OpenCode Zen", "", "",
            secrets: new Dictionary<string, string> { ["OPENCODE_API_KEY"] = "oc-key" });
        keyed.ApiKey.Should().Be("oc-key");
        keyed.Usable.Should().BeTrue();
    }

    [Fact]
    public void OpenCodeZen_DoesNotReceiveLegacyGeminiKey()
    {
        var ep = ModelEndpoints.Resolve("OpenCode Zen", "", "", "gemini-legacy-key",
            _ => null, _ => null);
        ep.Vendor.Should().Be("opencode");
        ep.ApiKey.Should().BeEmpty();
        ep.Usable.Should().BeFalse();
    }

    [Fact]
    public void OpenCodeAliases_AndLegacyUrls_ResolveToModernEndpoint()
    {
        foreach (var name in new[] { "opencode", "opencode-zen", "zen", "OpenCode (Free)", "opencode zen" })
        {
            var ep = Resolve(name, "mimo-v2.6-flash-free", "");
            ep.Vendor.Should().Be("opencode");
            ep.BaseUrl.Should().Be("https://opencode.ai/inference/openai/v1");
            ep.RequiresApiKey.Should().BeTrue();
        }
        ModelEndpoints.NormalizeBaseUrl("https://opencode.ai/zen/v1/")
            .Should().Be("https://opencode.ai/inference/openai/v1");
        ModelEndpoints.NormalizeBaseUrl("https://opencode.ai/inference/v1")
            .Should().Be("https://opencode.ai/inference/openai/v1");
    }

    [Fact]
    public void ParseModels_ReadsOpenCodeModalitiesInput()
    {
        var models = ModelEndpoints.ParseModels("""
            {"data":[
              {"id":"mimo-v2.6-flash-free","modalities":{"input":["text","image","audio"]}},
              {"id":"deepseek-v4.1-flash-free","modalities":{"input":["text"]}},
              {"id":"big-pickle","modalities":{"input":["text","image/png"]}}]}
            """);
        models.Should().HaveCount(3);
        models[0].Vision.Should().BeTrue();
        models[0].AudioInput.Should().BeTrue();
        models[1].Vision.Should().BeFalse();
        models[1].AudioInput.Should().BeFalse();
        models[2].Vision.Should().BeTrue();
    }

    [Fact]
    public void Anthropic_ResolvesNativeProtocol_AndTranslatesMessages()
    {
        var ep = Resolve("Anthropic", "claude-sonnet-4-5", "",
            secrets: new Dictionary<string, string> { ["ANTHROPIC_API_KEY"] = "ak" });
        ep.Protocol.Should().Be(ModelProtocol.Anthropic);
        ep.Vendor.Should().Be("anthropic");
        ep.Usable.Should().BeTrue();

        var gemini = """
            {"systemInstruction":{"parts":[{"text":"SYS"}]},
             "contents":[{"role":"user","parts":[
               {"text":"hello"},
               {"inlineData":{"mimeType":"image/png","data":"IMG"}}]}],
             "generationConfig":{"temperature":0.1,"maxOutputTokens":64}}
            """;
        var json = ModelEndpoints.ToAnthropicMessagesPayload(ep, gemini);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("model").GetString().Should().Be("claude-sonnet-4-5");
        root.GetProperty("system").GetString().Should().Be("SYS");
        root.GetProperty("max_tokens").GetInt32().Should().Be(64);
        var content = root.GetProperty("messages")[0].GetProperty("content");
        content[0].GetProperty("type").GetString().Should().Be("text");
        content[1].GetProperty("type").GetString().Should().Be("image");
        content[1].GetProperty("source").GetProperty("media_type").GetString().Should().Be("image/png");
    }

    [Fact]
    public void TokenHarborFreeAllowance429_ExplainsResetAndPaidOption()
    {
        var ep = new ModelEndpoint(
            ModelProtocol.OpenAICompatible,
            "openai-compatible",
            "https://tokenharbor.ai/v1",
            "key",
            "deepseek-v4.1-flash:free",
            false,
            "OpenAI-compatible (custom)");
        var detail = "You've used this period's free allowance. Your next rolling 7-day period starts on " +
            "26 Dec 2026 at 13:01 UTC. Use the paid model 'deepseek-v4.1-flash' to keep going, or subscribe to a Token Harbor Pass.";

        var result = ModelClient.ClassifyFailure(ep, 429, detail, timedOut: false);

        result.Ok.Should().BeFalse();
        result.AuthRejected.Should().BeFalse();
        result.StatusCode.Should().Be(429);
        result.Message.Should().Contain("free-model allowance exhausted");
        result.Message.Should().Contain("tokenharbor.ai");
        result.Message.Should().Contain("26 Dec 2026 at 13:01 UTC");
        result.Message.Should().Contain("'deepseek-v4.1-flash'");
    }
}
