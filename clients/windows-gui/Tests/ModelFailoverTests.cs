using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class ModelFailoverTests
{
    private const string GeminiPayload = """
        {"contents":[{"role":"user","parts":[{"text":"hi"}]}],
         "generationConfig":{"responseMimeType":"application/json","temperature":0.1,"maxOutputTokens":16}}
        """;

    private static ModelEndpoint Endpoint(string baseUrl, string model = "primary") =>
        new(ModelProtocol.OpenAICompatible, "openai-compatible", baseUrl, "", model, false, "Test");

    private static string StreamText(string content, string? reasoning = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(reasoning))
        {
            sb.Append("data: ")
                .Append(JsonSerializer.Serialize(new { choices = new[] { new { delta = new { reasoning_content = reasoning } } } }))
                .Append("\n\n");
        }
        sb.Append("data: ")
            .Append(JsonSerializer.Serialize(new { choices = new[] { new { delta = new { content } } } }))
            .Append("\n\ndata: [DONE]\n\n");
        return sb.ToString();
    }

    [Theory]
    [InlineData(0, "", "Network")]
    [InlineData(408, "", "Timeout")]
    [InlineData(401, "", "Auth")]
    [InlineData(403, "", "Auth")]
    [InlineData(400, "invalid api key", "Auth")]
    [InlineData(429, "", "RateLimit")]
    [InlineData(402, "", "Payment")]
    [InlineData(400, "bad parameter", "BadRequest")]
    [InlineData(404, "", "NotFound")]
    [InlineData(503, "", "Server")]
    public void ClassifyStatus_MapsStatusAndAuthSignals(int status, string detail, string expected)
    {
        ModelFailoverPolicy.ClassifyStatus(status, detail)
            .Should().Be(Enum.Parse<ModelFailureKind>(expected));
    }

    [Fact]
    public void CooldownFor_HonorsRetryAfter_AndCapsAtFiveMinutes()
    {
        ModelFailoverPolicy.CooldownFor(ModelFailureKind.RateLimit, TimeSpan.FromSeconds(45))
            .Should().Be(TimeSpan.FromSeconds(45));
        ModelFailoverPolicy.CooldownFor(ModelFailureKind.RateLimit, null)
            .Should().Be(TimeSpan.FromSeconds(20));
        ModelFailoverPolicy.CooldownFor(ModelFailureKind.Payment, null)
            .Should().Be(TimeSpan.FromSeconds(60));
        ModelFailoverPolicy.CooldownFor(ModelFailureKind.Server, TimeSpan.FromHours(1))
            .Should().Be(TimeSpan.FromMinutes(5));
        ModelFailoverPolicy.CooldownFor(ModelFailureKind.None, null)
            .Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void ShouldRetryPlain_OnlyForSchemaOrParameterIncompatibility()
    {
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            429, ModelFailureKind.RateLimit, "rate limited")).Should().BeFalse();
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            400, ModelFailureKind.BadRequest, "bad", detail: "invalid request")).Should().BeFalse();
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            400, ModelFailureKind.BadRequest, "bad", detail: "response_format is not supported")).Should().BeTrue();
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            400, ModelFailureKind.BadRequest, "bad", detail: "max_tokens is unsupported")).Should().BeTrue();
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            400, ModelFailureKind.BadRequest, "bad", detail: "temperature is not supported")).Should().BeTrue();
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            400, ModelFailureKind.BadRequest, "bad", detail: "reasoning_effort is not supported")).Should().BeTrue();
        ModelFailoverPolicy.ShouldRetryPlain(new ModelCallException(
            400, ModelFailureKind.BadRequest, "bad", detail: "reasoning effort unsupported")).Should().BeTrue();
    }

    [Fact]
    public void BuildPlainRetryPayload_StripsSchemaAndRenamesRejectedFields()
    {
        const string payload = """
            {"model":"m","messages":[],"response_format":{"type":"json_object"},
             "stream":true,"stream_options":{"include_usage":true},
             "max_tokens":160,"temperature":0.1}
            """;

        var retried = ModelFailoverPolicy.BuildPlainRetryPayload(
            payload, "max_tokens unsupported; temperature not supported");
        using var doc = JsonDocument.Parse(retried);
        var root = doc.RootElement;
        root.TryGetProperty("response_format", out _).Should().BeFalse();
        root.TryGetProperty("stream", out _).Should().BeFalse();
        root.TryGetProperty("stream_options", out _).Should().BeFalse();
        root.TryGetProperty("max_tokens", out _).Should().BeFalse();
        root.TryGetProperty("temperature", out _).Should().BeFalse();
        root.GetProperty("max_completion_tokens").GetInt32().Should().Be(160);
        root.GetProperty("model").GetString().Should().Be("m");

        const string withReasoning = """
            {"model":"m","messages":[],"response_format":{"type":"json_object"},"reasoning_effort":"none"}
            """;
        var withoutReasoning = ModelFailoverPolicy.BuildPlainRetryPayload(
            withReasoning, "reasoning_effort unsupported");
        using var strippedDoc = JsonDocument.Parse(withoutReasoning);
        strippedDoc.RootElement.TryGetProperty("reasoning_effort", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ReasoningEffort400_RetriesWithoutIt_ThenCachesCapability()
    {
        ModelHealth.Reset();
        using var server = new LoopbackServer(request =>
        {
            if (request.Body.Contains("reasoning_effort", StringComparison.Ordinal))
            {
                return new Response(400, """{"error":{"message":"reasoning_effort is not supported by this model"}}""");
            }
            return request.Body.Contains("\"stream\":true", StringComparison.Ordinal)
                ? new Response(200, StreamText("""{"ok":true}"""), "text/event-stream")
                : new Response(200, """{"choices":[{"message":{"content":"{\"ok\":true}"}}]}""");
        });
        try
        {
            var endpoint = Endpoint(server.BaseUrl, "m");
            var first = await ModelClient.CallJsonAsync(endpoint, GeminiPayload, null, CancellationToken.None);
            first.Should().Be("""{"ok":true}""");
            server.RequestCount.Should().Be(2);
            server.Requests.First().Body.Should().Contain("reasoning_effort");
            server.Requests.Last().Body.Should().NotContain("reasoning_effort");
            ModelHealth.IsReasoningEffortUnsupported(endpoint).Should().BeTrue();

            var second = await ModelClient.CallJsonAsync(endpoint, GeminiPayload, null, CancellationToken.None);
            second.Should().Be("""{"ok":true}""");
            server.RequestCount.Should().Be(3);
            server.Requests.Last().Body.Should().NotContain("reasoning_effort");
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task ReasoningOnlyJson_IsSalvagedInStreamingAndNonStreamingReplies()
    {
        ModelHealth.Reset();
        using var streamServer = new LoopbackServer(_ => new Response(
            200, StreamText("", reasoning: """{"ok":true}"""), "text/event-stream"));
        using var plainServer = new LoopbackServer(request =>
            request.Body.Contains("\"stream\":true", StringComparison.Ordinal)
                ? new Response(400, """{"error":{"message":"response_format is not supported"}}""")
                : new Response(200, """{"choices":[{"message":{"content":"","reasoning_content":"```json\n{\"ok\":true}\n```"}}]}"""));
        try
        {
            var partials = new ConcurrentQueue<string>();
            var streaming = await ModelClient.CallJsonAsync(
                Endpoint(streamServer.BaseUrl, "m"), GeminiPayload, text => partials.Enqueue(text), CancellationToken.None);
            streaming.Should().Be("""{"ok":true}""");
            partials.Should().Equal("""{"ok":true}""");

            var plain = await ModelClient.CallJsonAsync(
                Endpoint(plainServer.BaseUrl, "m"), GeminiPayload, null, CancellationToken.None);
            plain.Should().Be("""{"ok":true}""");
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task ReasoningOnlyProse_IsNeverExposedOrSalvaged()
    {
        ModelHealth.Reset();
        using var server = new LoopbackServer(_ => new Response(
            200, StreamText("", reasoning: "private chain of thought"), "text/event-stream"));
        var partials = new ConcurrentQueue<string>();
        try
        {
            var endpoint = Endpoint(server.BaseUrl, "m");
            var error = await FluentActions.Awaiting(() =>
                    ModelClient.CallJsonWithFallbackAsync(
                        endpoint, null, GeminiPayload, text => partials.Enqueue(text), CancellationToken.None))
                .Should().ThrowAsync<ModelCallException>();
            error.Which.Kind.Should().Be(ModelFailureKind.Format);
            partials.Should().BeEmpty();
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task ConnectionTest_HandlesReasoningEffortRejectionAndCachesIt()
    {
        ModelHealth.Reset();
        using var server = new LoopbackServer(request =>
            request.Body.Contains("reasoning_effort", StringComparison.Ordinal)
                ? new Response(400, """{"error":{"message":"reasoning_effort is not supported"}}""")
                : new Response(200, """{"choices":[{"message":{"content":"OK"}}]}"""));
        try
        {
            var endpoint = Endpoint(server.BaseUrl, "m");
            var result = await ModelClient.TestConnectionAsync(endpoint, CancellationToken.None);
            result.Ok.Should().BeTrue();
            result.Message.Should().Contain("OK");
            server.RequestCount.Should().Be(2);
            server.Requests.First().Body.Should().Contain("reasoning_effort");
            server.Requests.Last().Body.Should().NotContain("reasoning_effort");
            ModelHealth.IsReasoningEffortUnsupported(endpoint).Should().BeTrue();
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public void ParseEndpointList_SplitsProvidersAndKeepsColonModelIds()
    {
        var specs = ModelFailoverPolicy.ParseEndpointList(
            "anthropic:claude-sonnet-4-5, gpt-oss:20b; \"Google Gemini:gemini-2.5-flash\" or ollama:llama3.1\nopenai:");

        specs.Should().Equal(
            new ModelTargetSpec("anthropic", "claude-sonnet-4-5"),
            new ModelTargetSpec("", "gpt-oss:20b"),
            new ModelTargetSpec("Google Gemini", "gemini-2.5-flash"),
            new ModelTargetSpec("ollama", "llama3.1"),
            new ModelTargetSpec("openai", ""));
    }

    [Fact]
    public void ResolveFallbackEndpoints_ResolvesSavedCredentials_AndIgnoresDuplicatesAndEnv()
    {
        ModelHealth.Reset();
        var primary = Endpoint("http://127.0.0.1:1234/v1", "primary-model");
        var secrets = new Dictionary<string, string>
        {
            ["ANTHROPIC_API_KEY"] = "ak",
            ["GEMINI_API_KEY"] = "gk",
        };
        var env = new Dictionary<string, string>
        {
            ["VOXCLICK_PROVIDER"] = "OpenRouter",
            ["VOXCLICK_MODEL"] = "should-not-use",
            ["VOXCLICK_BASE_URL"] = "http://bad",
            ["VOXCLICK_API_KEY"] = "bad",
            ["ANTHROPIC_API_KEY"] = "env-should-not-override",
            ["OPENAI_COMPATIBLE_API_KEY"] = "env-should-not-override",
        };
        string? Secret(string account) => secrets.TryGetValue(account, out var value) ? value : null;
        string? Env(string name) => env.TryGetValue(name, out var value) ? value : null;

        var resolved = ModelFailoverPolicy.ResolveFallbackEndpoints(
            primary,
            "Anthropic:claude-sonnet-4-5, backup-model, Google Gemini:gemini-2.5-flash, backup-model, OpenCode Zen:mimo-v2.6-flash-free, primary-model",
            Secret,
            Env);

        resolved.Should().HaveCount(3);
        resolved[0].Protocol.Should().Be(ModelProtocol.Anthropic);
        resolved[0].BaseUrl.Should().Be("https://api.anthropic.com/v1");
        resolved[0].Model.Should().Be("claude-sonnet-4-5");
        resolved[0].ApiKey.Should().Be("ak");

        resolved[1].Protocol.Should().Be(ModelProtocol.OpenAICompatible);
        resolved[1].BaseUrl.Should().Be(primary.BaseUrl);
        resolved[1].Model.Should().Be("backup-model");
        resolved[1].ApiKey.Should().BeEmpty();

        resolved[2].Protocol.Should().Be(ModelProtocol.Gemini);
        resolved[2].Model.Should().Be("gemini-2.5-flash");
        resolved[2].ApiKey.Should().Be("gk");

        resolved.Should().NotContain(endpoint =>
            endpoint.Model == "should-not-use" ||
            endpoint.ApiKey == "bad" ||
            endpoint.ApiKey == "env-should-not-override");
    }

    [Fact]
    public void OrderedCandidates_SkipsEndpointsInActiveCooldown()
    {
        ModelHealth.Reset();
        try
        {
            var primary = Endpoint("http://127.0.0.1:1234/v1", "primary-model");
            var fallback = Endpoint("http://127.0.0.1:5678/v1", "fallback-model");
            ModelHealth.ReportFailure(primary, new ModelCallException(
                429, ModelFailureKind.RateLimit, "limit", retryAfter: TimeSpan.FromSeconds(30)));

            var ordered = ModelFailoverPolicy.OrderedCandidates(primary, new[] { fallback });
            ordered.Should().ContainSingle();
            ordered[0].Model.Should().Be("fallback-model");
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task RateLimit_FailsFast_WithoutDuplicatePost_AndCoolsDownEndpoint()
    {
        ModelHealth.Reset();
        using var server = new LoopbackServer(_ => new Response(
            429,
            """{"error":{"message":"free allowance exhausted"}}""",
            Headers: new Dictionary<string, string> { ["Retry-After"] = "30" }));
        var endpoint = Endpoint(server.BaseUrl, "primary");
        try
        {
            var first = await FluentActions.Awaiting(() =>
                    ModelClient.CallJsonAsync(endpoint, GeminiPayload, null, CancellationToken.None))
                .Should().ThrowAsync<ModelCallException>();
            first.Which.Kind.Should().Be(ModelFailureKind.RateLimit);
            first.Which.StatusCode.Should().Be(429);
            server.RequestCount.Should().Be(1);

            ModelHealth.TryGetActive(endpoint, out var cooldown).Should().BeTrue();
            cooldown.Kind.Should().Be(ModelFailureKind.RateLimit);
            (cooldown.Until > DateTimeOffset.UtcNow.AddSeconds(20)).Should().BeTrue();

            var second = await FluentActions.Awaiting(() =>
                    ModelClient.CallJsonAsync(endpoint, GeminiPayload, null, CancellationToken.None))
                .Should().ThrowAsync<ModelCallException>();
            second.Which.Message.Should().Contain("retry in");
            server.RequestCount.Should().Be(1);
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task FallbackRuns_WhenPrimaryIsRateLimited_AndReasoningStaysOutOfContent()
    {
        ModelHealth.Reset();
        using var primary = new LoopbackServer(_ => new Response(
            429, """{"error":{"message":"quota exhausted"}}"""));
        using var backup = new LoopbackServer(_ => new Response(
            200, StreamText("""{"ok":true}""", reasoning: "private chain of thought"),
            "text/event-stream"));
        var primaryEndpoint = Endpoint(primary.BaseUrl, "primary");
        var fallbackEndpoint = Endpoint(backup.BaseUrl, "backup");
        var partials = new ConcurrentQueue<string>();
        try
        {
            var result = await ModelClient.CallJsonWithFallbackAsync(
                primaryEndpoint,
                new[] { fallbackEndpoint },
                GeminiPayload,
                text => partials.Enqueue(text),
                CancellationToken.None,
                hedgeAfterMs: 5000);

            result.Should().Be("""{"ok":true}""");
            primary.RequestCount.Should().Be(1);
            backup.RequestCount.Should().Be(1);
            partials.Should().NotBeEmpty();
            partials.Should().Contain("""{"ok":true}""");
            partials.All(text => !text.Contains("private chain of thought")).Should().BeTrue();
            ModelHealth.TryGetActive(primaryEndpoint, out _).Should().BeTrue();
            ModelHealth.TryGetActive(fallbackEndpoint, out _).Should().BeFalse();
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task SlowPrimary_IsHedged_AndCancelled_WhenFallbackAnswersFirst()
    {
        ModelHealth.Reset();
        using var slow = new LoopbackServer(_ => new Response(
            200, StreamText("slow"), "text/event-stream", DelayMs: 5000));
        using var fast = new LoopbackServer(_ => new Response(
            200, StreamText("fast"), "text/event-stream", DelayMs: 20));
        var primaryEndpoint = Endpoint(slow.BaseUrl, "primary");
        var fallbackEndpoint = Endpoint(fast.BaseUrl, "backup");
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var result = await ModelClient.CallJsonWithFallbackAsync(
                primaryEndpoint,
                new[] { fallbackEndpoint },
                GeminiPayload,
                null,
                CancellationToken.None,
                hedgeAfterMs: 120);
            stopwatch.Stop();

            result.Should().Be("fast");
            stopwatch.ElapsedMilliseconds.Should().BeLessThan(2000);
            slow.RequestCount.Should().Be(1);
            fast.RequestCount.Should().Be(1);
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    [Fact]
    public async Task Schema400_RetriesOnceWithoutStreamingOrSchema_ButOther400DoesNotDuplicate()
    {
        ModelHealth.Reset();
        using var schemaServer = new LoopbackServer(request =>
            request.Body.Contains("response_format", StringComparison.Ordinal)
                ? new Response(400, """{"error":{"message":"response_format is not supported"}}""")
                : new Response(200, """{"choices":[{"message":{"content":"{\"ok\":true}"}}]}"""));
        try
        {
            var endpoint = Endpoint(schemaServer.BaseUrl, "m");
            var result = await ModelClient.CallJsonAsync(
                endpoint, GeminiPayload, null, CancellationToken.None);
            result.Should().Be("""{"ok":true}""");
            schemaServer.RequestCount.Should().Be(2);
            schemaServer.Requests.Last().Body.Should().NotContain("response_format");
        }
        finally
        {
            ModelHealth.Reset();
        }

        using var genericServer = new LoopbackServer(_ => new Response(
            400, """{"error":{"message":"invalid request"}}"""));
        try
        {
            var endpoint = Endpoint(genericServer.BaseUrl, "m");
            var error = await FluentActions.Awaiting(() =>
                    ModelClient.CallJsonAsync(endpoint, GeminiPayload, null, CancellationToken.None))
                .Should().ThrowAsync<ModelCallException>();
            error.Which.Kind.Should().Be(ModelFailureKind.BadRequest);
            genericServer.RequestCount.Should().Be(1);
        }
        finally
        {
            ModelHealth.Reset();
        }
    }

    private sealed record RequestInfo(string Method, string Path, string Body);

    private sealed record Response(
        int Status,
        string Body,
        string ContentType = "application/json",
        Dictionary<string, string>? Headers = null,
        int DelayMs = 0);

    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<RequestInfo, Response> _handler;
        private int _requests;

        public LoopbackServer(Func<RequestInfo, Response> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}/v1";
            _ = AcceptLoopAsync();
        }

        public string BaseUrl { get; }
        public int RequestCount => Volatile.Read(ref _requests);
        public ConcurrentQueue<RequestInfo> Requests { get; } = new();

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var request = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                    if (request == null) return;
                    Interlocked.Increment(ref _requests);
                    Requests.Enqueue(request);
                    var response = _handler(request);
                    if (response.DelayMs > 0)
                    {
                        await Task.Delay(response.DelayMs, _cts.Token).ConfigureAwait(false);
                    }
                    await WriteResponseAsync(stream, response, _cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Client cancellation or test teardown.
                }
            }
        }

        private static async Task<RequestInfo?> ReadRequestAsync(Stream stream, CancellationToken token)
        {
            var head = new List<byte>(512);
            var one = new byte[1];
            while (true)
            {
                var read = await stream.ReadAsync(one.AsMemory(0, 1), token).ConfigureAwait(false);
                if (read == 0) return null;
                head.Add(one[0]);
                var count = head.Count;
                if (count >= 4 &&
                    head[count - 4] == 13 && head[count - 3] == 10 &&
                    head[count - 2] == 13 && head[count - 1] == 10)
                {
                    break;
                }
            }

            var lines = Encoding.ASCII.GetString(head.ToArray())
                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;
            var requestLine = lines[0].Split(' ');
            var method = requestLine.Length > 0 ? requestLine[0] : "GET";
            var path = requestLine.Length > 1 ? requestLine[1] : "/";
            var contentLength = 0;
            foreach (var line in lines.Skip(1))
            {
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                if (line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(line[(colon + 1)..].Trim(), out contentLength);
                }
            }

            var body = "";
            if (contentLength > 0)
            {
                var bytes = new byte[contentLength];
                var total = 0;
                while (total < contentLength)
                {
                    var read = await stream.ReadAsync(bytes.AsMemory(total, contentLength - total), token)
                        .ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                }
                body = Encoding.UTF8.GetString(bytes, 0, total);
            }
            return new RequestInfo(method, path, body);
        }

        private static async Task WriteResponseAsync(Stream stream, Response response, CancellationToken token)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(response.Body);
            var reason = response.Status switch
            {
                200 => "OK",
                400 => "Bad Request",
                429 => "Too Many Requests",
                500 => "Internal Server Error",
                _ => "Status",
            };
            var head = new StringBuilder()
                .Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(reason).Append("\r\n")
                .Append("Content-Type: ").Append(response.ContentType).Append("\r\n")
                .Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n")
                .Append("Connection: close\r\n");
            if (response.Headers != null)
            {
                foreach (var header in response.Headers)
                {
                    head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                }
            }
            head.Append("\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), token).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }
}
