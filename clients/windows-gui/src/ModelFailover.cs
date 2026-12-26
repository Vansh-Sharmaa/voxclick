using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

internal enum ModelFailureKind
{
    None,
    Auth,
    RateLimit,
    Payment,
    BadRequest,
    NotFound,
    Server,
    Timeout,
    Network,
    Format,
    Unknown,
}

/// <summary>
/// A classified provider call failure. Calling code and the fallback runner
/// use <see cref="Kind"/> and <see cref="RetryAfter"/> instead of parsing
/// transport exception text.
/// </summary>
internal sealed class ModelCallException : HttpRequestException
{
    public ModelCallException(
        int statusCode,
        ModelFailureKind kind,
        string message,
        TimeSpan? retryAfter = null,
        string detail = "",
        Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        Kind = kind;
        RetryAfter = retryAfter;
        Detail = detail ?? "";
    }

    public new int StatusCode { get; }
    public ModelFailureKind Kind { get; }
    public TimeSpan? RetryAfter { get; }
    public string Detail { get; }
    public bool IsTransient => Kind is ModelFailureKind.RateLimit or ModelFailureKind.Payment or
        ModelFailureKind.Server or ModelFailureKind.Timeout or ModelFailureKind.Network;
}

internal readonly record struct ModelCooldown(
    DateTimeOffset Until,
    int StatusCode,
    ModelFailureKind Kind,
    string Message);

internal static class ModelHealth
{
    private static readonly ConcurrentDictionary<string, ModelCooldown> Cooling = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> NoReasoningEffort = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsReasoningEffortUnsupported(ModelEndpoint endpoint) =>
        NoReasoningEffort.ContainsKey(ModelFailoverPolicy.EndpointKey(endpoint));

    public static void MarkReasoningEffortUnsupported(ModelEndpoint endpoint) =>
        NoReasoningEffort[ModelFailoverPolicy.EndpointKey(endpoint)] = 0;

    public static void ReportSuccess(ModelEndpoint endpoint) =>
        Cooling.TryRemove(ModelFailoverPolicy.EndpointKey(endpoint), out _);

    public static void ReportFailure(ModelEndpoint endpoint, ModelCallException error)
    {
        var duration = ModelFailoverPolicy.CooldownFor(error.Kind, error.RetryAfter);
        if (duration <= TimeSpan.Zero) return;
        Cooling[ModelFailoverPolicy.EndpointKey(endpoint)] = new ModelCooldown(
            DateTimeOffset.UtcNow + duration, error.StatusCode, error.Kind, error.Message);
    }

    public static bool TryGetActive(ModelEndpoint endpoint, out ModelCooldown cooldown)
    {
        if (Cooling.TryGetValue(ModelFailoverPolicy.EndpointKey(endpoint), out cooldown) &&
            cooldown.Until > DateTimeOffset.UtcNow)
        {
            return true;
        }
        cooldown = default;
        return false;
    }

    public static ModelCallException CooldownException(ModelCooldown cooldown)
    {
        var remaining = cooldown.Until - DateTimeOffset.UtcNow;
        var seconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
        var message = cooldown.Message;
        if (message.IndexOf("retry in", StringComparison.OrdinalIgnoreCase) < 0)
        {
            message = $"{message} (retry in {seconds}s)";
        }
        return new ModelCallException(cooldown.StatusCode, cooldown.Kind, message);
    }

    public static void Reset()
    {
        Cooling.Clear();
        NoReasoningEffort.Clear();
    }
}

internal sealed record ModelTargetSpec(string Provider, string Model);

/// <summary>
/// Pure failover decisions: error classification, cooldown windows, fallback
/// spec parsing and payload adaptation. Kept free of network/UI so it is
/// unit-testable.
/// </summary>
internal static class ModelFailoverPolicy
{
    public const int DefaultHedgeAfterMs = 2200;

    private static readonly Regex ListSplit = new(
        @"\s*(?:,|;|\r?\n|\s+or\s+)\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string EndpointKey(ModelEndpoint endpoint) =>
        $"{endpoint.Protocol}|{ModelEndpoints.NormalizeBaseUrl(endpoint.BaseUrl)}|{endpoint.Model}|{endpoint.Vendor}";

    public static ModelFailureKind ClassifyStatus(int statusCode, string detail)
    {
        if (statusCode == 0) return ModelFailureKind.Network;
        if (statusCode == 408) return ModelFailureKind.Timeout;
        var lower = (detail ?? "").ToLowerInvariant();
        var authSignal = statusCode is 401 or 403 ||
            lower.Contains("api_key_invalid") || lower.Contains("api key not valid") ||
            lower.Contains("invalid api key") || lower.Contains("invalid_api_key") ||
            lower.Contains("incorrect api key") || lower.Contains("unauthorized");
        if (authSignal) return ModelFailureKind.Auth;
        if (statusCode == 429) return ModelFailureKind.RateLimit;
        if (statusCode == 402) return ModelFailureKind.Payment;
        if (statusCode == 400) return ModelFailureKind.BadRequest;
        if (statusCode == 404) return ModelFailureKind.NotFound;
        if (statusCode >= 500) return ModelFailureKind.Server;
        return ModelFailureKind.Unknown;
    }

    public static TimeSpan CooldownFor(ModelFailureKind kind, TimeSpan? retryAfter)
    {
        var fallback = kind switch
        {
            ModelFailureKind.RateLimit => TimeSpan.FromSeconds(20),
            ModelFailureKind.Payment => TimeSpan.FromSeconds(60),
            ModelFailureKind.Auth => TimeSpan.FromSeconds(30),
            ModelFailureKind.Server => TimeSpan.FromSeconds(5),
            ModelFailureKind.Timeout => TimeSpan.FromSeconds(5),
            ModelFailureKind.Network => TimeSpan.FromSeconds(3),
            ModelFailureKind.NotFound => TimeSpan.FromSeconds(15),
            ModelFailureKind.BadRequest => TimeSpan.FromSeconds(10),
            ModelFailureKind.Format => TimeSpan.FromSeconds(5),
            ModelFailureKind.Unknown => TimeSpan.FromSeconds(5),
            _ => TimeSpan.Zero,
        };
        var duration = retryAfter is { } ra && ra > TimeSpan.Zero ? ra : fallback;
        var cap = TimeSpan.FromMinutes(5);
        return duration > cap ? cap : duration;
    }

    public static bool IsReasoningEffortRejection(ModelCallException error)
    {
        if (error.StatusCode != 400 && error.Kind != ModelFailureKind.BadRequest) return false;
        var lower = $"{error.Detail} {error.Message}".ToLowerInvariant();
        return lower.Contains("reasoning_effort") || lower.Contains("reasoning effort");
    }

    public static bool ShouldRetryPlain(ModelCallException error)
    {
        if (error.StatusCode != 400 && error.Kind != ModelFailureKind.BadRequest) return false;
        var lower = $"{error.Detail} {error.Message}".ToLowerInvariant();
        return lower.Contains("response_format") ||
            lower.Contains("json_object") ||
            lower.Contains("json_schema") ||
            lower.Contains("stream_options") ||
            lower.Contains("reasoning_effort") ||
            lower.Contains("reasoning effort") ||
            lower.Contains("max_completion_tokens") ||
            (lower.Contains("max_tokens") && (lower.Contains("unsupported") || lower.Contains("not supported"))) ||
            (lower.Contains("stream") && (lower.Contains("unsupported") || lower.Contains("not supported"))) ||
            (lower.Contains("temperature") && (lower.Contains("unsupported") || lower.Contains("not supported")));
    }

    public static string BuildPlainRetryPayload(string chatPayloadJson, string detail)
    {
        try
        {
            var obj = JsonNode.Parse(chatPayloadJson) as JsonObject;
            if (obj == null) return chatPayloadJson;
            obj.Remove("response_format");
            obj.Remove("stream_options");
            obj.Remove("stream");
            var lower = (detail ?? "").ToLowerInvariant();
            if (lower.Contains("max_completion_tokens") ||
                (lower.Contains("max_tokens") && (lower.Contains("unsupported") || lower.Contains("not supported"))))
            {
                if (obj["max_tokens"] is { } maxTokens)
                {
                    obj["max_completion_tokens"] = maxTokens.DeepClone();
                    obj.Remove("max_tokens");
                }
            }
            if (lower.Contains("temperature") && (lower.Contains("unsupported") || lower.Contains("not supported")))
            {
                obj.Remove("temperature");
            }
            if (lower.Contains("reasoning_effort") || lower.Contains("reasoning effort"))
            {
                obj.Remove("reasoning_effort");
            }
            return obj.ToJsonString();
        }
        catch (JsonException)
        {
            return chatPayloadJson;
        }
    }

    public static bool ShouldTryFallback(ModelCallException error) => error.Kind != ModelFailureKind.None;

    public static IReadOnlyList<ModelTargetSpec> ParseEndpointList(string? spec)
    {
        var text = (spec ?? "").Trim();
        if (text.Length == 0) return Array.Empty<ModelTargetSpec>();
        var result = new List<ModelTargetSpec>();
        foreach (var raw in ListSplit.Split(text))
        {
            var token = raw.Trim().Trim('"', '\'');
            if (token.Length == 0) continue;
            var colon = token.IndexOf(':');
            string provider;
            string model;
            // Only treat "prefix:rest" as provider:model when the prefix is a
            // known provider; Ollama-style model ids such as "gpt-oss:20b"
            // stay model-only on the primary provider.
            if (colon > 0 && BrainLaunch.ProviderForName(token[..colon].Trim()) != null)
            {
                provider = token[..colon].Trim();
                model = token[(colon + 1)..].Trim();
            }
            else
            {
                provider = "";
                model = token;
            }
            if (provider.Length == 0 && model.Length == 0) continue;
            result.Add(new ModelTargetSpec(provider, model));
        }
        return result;
    }

    public static IReadOnlyList<ModelEndpoint> ResolveFallbackEndpoints(
        ModelEndpoint primary,
        string? spec,
        Func<string, string?> secretFor,
        Func<string, string?> env)
    {
        var resolved = new List<ModelEndpoint>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { EndpointKey(primary) };
        foreach (var target in ParseEndpointList(spec))
        {
            ModelEndpoint? endpoint;
            if (string.IsNullOrWhiteSpace(target.Provider))
            {
                endpoint = ModelEndpoints.WithModel(primary, target.Model);
            }
            else
            {
                var baseEndpoint = ModelEndpoints.Resolve(
                    target.Provider, "", null, null, secretFor, env, ignoreEnvOverrides: true);
                endpoint = string.IsNullOrWhiteSpace(target.Model)
                    ? baseEndpoint
                    : ModelEndpoints.WithModel(baseEndpoint, target.Model);
            }
            if (endpoint == null || !endpoint.Usable) continue;
            if (!seen.Add(EndpointKey(endpoint))) continue;
            resolved.Add(endpoint);
        }
        return resolved;
    }

    /// <summary>
    /// Fresh endpoints in try order: primary first, configured fallbacks after.
    /// Endpoints in an active cooldown are skipped.
    /// </summary>
    public static IReadOnlyList<ModelEndpoint> OrderedCandidates(
        ModelEndpoint primary,
        IReadOnlyList<ModelEndpoint>? fallbacks)
    {
        var all = new List<ModelEndpoint>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(ModelEndpoint? endpoint)
        {
            if (endpoint == null || !endpoint.Usable) return;
            if (seen.Add(EndpointKey(endpoint))) all.Add(endpoint);
        }
        Add(primary);
        if (fallbacks != null)
        {
            foreach (var fallback in fallbacks) Add(fallback);
        }
        return all.Where(endpoint => !ModelHealth.TryGetActive(endpoint, out _)).ToList();
    }

    public static string FormatRole(ModelEndpoint endpoint) =>
        string.IsNullOrWhiteSpace(endpoint.Label) ? endpoint.Vendor : endpoint.Label;
}
