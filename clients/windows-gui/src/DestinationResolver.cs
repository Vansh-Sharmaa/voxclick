using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Freefall.Windows;

/// <summary>How the user wants a named destination opened.</summary>
public enum DestinationIntent
{
    Any,
    App,
    Browser,
}

public enum DestinationKind
{
    Unresolved,
    App,
    Url,
}

/// <summary>Which piece of evidence decided the destination.</summary>
public enum DestinationSource
{
    None,
    ExplicitUrl,
    ExplicitIntent,
    LearnedPreference,
    RunningWindow,
    InstalledApp,
    WebFallback,
}

public sealed class OpenDestination
{
    public DestinationKind Kind { get; init; }
    public DestinationIntent Intent { get; init; }
    public DestinationSource Source { get; init; }
    public string Query { get; init; } = "";
    public string Url { get; init; } = "";
    public string DisplayName { get; init; } = "";
    /// <summary>Name of the installed app or running window that matched, when applicable.</summary>
    public string MatchedName { get; init; } = "";
}

/// <summary>Local evidence about a destination, injected so resolution stays pure and testable.</summary>
public sealed class DestinationEvidence
{
    public DestinationIntent SpokenIntent { get; init; }
    public DestinationIntent LearnedIntent { get; init; }
    public string? RunningWindowTitle { get; init; }
    public string? InstalledAppName { get; init; }
    public string? WebUrl { get; init; }
}

/// <summary>
/// Evidence-ranked destination resolution: what the user said, then what the
/// user taught us, then the running windows, then the installed app catalog,
/// then the OS/known web table last. Source-tree tables never outrank the
/// machine.
/// </summary>
public static class DestinationResolver
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex CorrectionPunctuation = new(@"[,.;:!?]+", RegexOptions.Compiled);

    private static readonly Regex BrowserSuffix = new(
        @"^(?<target>.+?)\s+(?:in|on)\s+(?:the\s+|my\s+|a\s+)?(?:(?:web\s+)?browser|web|internet)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AppSuffix = new(
        @"^(?<target>.+?)\s+(?:(?:desktop\s+)?app|application|program|desktop(?:\s+version)?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] NegativeWords = { "no", "nope", "nah", "wrong", "that's", "thats" };

    private static readonly string[] CorrectionLeads =
    {
        "i meant", "i mean", "i wanted", "i want",
        "open it in the", "open it in", "open in the", "open in", "open the",
        "use the", "use", "it's the", "its the", "the", "in the", "on the", "in", "on",
    };

    private static readonly HashSet<string> AppPhrases = new(StringComparer.Ordinal)
    {
        "app", "application", "program", "desktop", "desktop app", "installed app", "app version", "desktop version",
    };

    private static readonly HashSet<string> BrowserPhrases = new(StringComparer.Ordinal)
    {
        "browser", "web browser", "web", "website", "site", "online", "internet", "browser version", "web version",
    };

    /// <summary>
    /// Splits an open target from a spoken destination hint:
    /// "whatsapp in the browser" -&gt; ("whatsapp", Browser);
    /// "the whatsapp app" -&gt; ("whatsapp", App).
    /// </summary>
    public static bool TryParseIntent(string? raw, out string target, out DestinationIntent intent)
    {
        intent = DestinationIntent.Any;
        var text = Clean(raw);
        target = text;
        if (text.Length == 0) return false;

        var browser = BrowserSuffix.Match(text);
        if (browser.Success)
        {
            var inner = Clean(browser.Groups["target"].Value);
            if (inner.Length > 0)
            {
                target = StripArticle(inner);
                intent = DestinationIntent.Browser;
                return true;
            }
        }

        var app = AppSuffix.Match(text);
        if (app.Success)
        {
            var inner = Clean(app.Groups["target"].Value);
            if (inner.Length > 0)
            {
                target = StripArticle(inner);
                intent = DestinationIntent.App;
                return true;
            }
        }

        target = StripArticle(text);
        return false;
    }

    /// <summary>
    /// Recognizes a short correction of the last open ("no, the app",
    /// "I meant the browser", "the web version", "open it in the app instead").
    /// </summary>
    public static bool TryParseCorrection(string? utterance, out DestinationIntent intent)
    {
        intent = DestinationIntent.Any;
        var text = Clean(utterance).ToLowerInvariant();
        if (text.Length == 0) return false;
        text = CorrectionPunctuation.Replace(text, " ");
        var words = Spaces.Replace(text, " ").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count == 0 || words.Count > 9) return false;

        var hadNegative = false;
        var changed = true;
        while (changed && words.Count > 0)
        {
            changed = false;
            if (NegativeWords.Contains(words[0]))
            {
                words.RemoveAt(0);
                hadNegative = true;
                changed = true;
                continue;
            }
            if (words.Count >= 2 && words[0] == "not" && (words[1] == "that" || words[1] == "this"))
            {
                words.RemoveRange(0, 2);
                hadNegative = true;
                changed = true;
                continue;
            }
        }

        // A bare "open the app" without a correction cue is a normal command.
        if (!hadNegative && words.Count > 0 && words[0] == "open" && !words.Contains("instead"))
        {
            return false;
        }

        changed = true;
        while (changed && words.Count > 0)
        {
            changed = false;
            var rest = string.Join(" ", words);
            foreach (var lead in CorrectionLeads)
            {
                if (rest == lead) { words.Clear(); changed = true; break; }
                if (rest.StartsWith(lead + " ", StringComparison.Ordinal))
                {
                    words = rest.Substring(lead.Length).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                    changed = true;
                    break;
                }
            }
        }

        while (words.Count > 0 && (words[^1] is "instead" or "please" or "version" or "one"))
        {
            words.RemoveAt(words.Count - 1);
        }
        if (words.Count == 0) return false;

        var phrase = string.Join(" ", words);
        if (AppPhrases.Contains(phrase))
        {
            intent = DestinationIntent.App;
            return true;
        }
        if (BrowserPhrases.Contains(phrase))
        {
            intent = DestinationIntent.Browser;
            return true;
        }
        return false;
    }

    public static OpenDestination Resolve(string? rawTarget, DestinationEvidence? evidence)
    {
        evidence ??= new DestinationEvidence();
        TryParseIntent(rawTarget, out var query, out var parsedIntent);
        if (query.Length == 0)
        {
            return new OpenDestination { Kind = DestinationKind.Unresolved, Query = "" };
        }

        // 1. A URL or domain in the request is unambiguous.
        if (TryExplicitUrl(query, out var explicitUrl))
        {
            return new OpenDestination
            {
                Kind = DestinationKind.Url,
                Intent = DestinationIntent.Browser,
                Source = DestinationSource.ExplicitUrl,
                Query = query,
                Url = explicitUrl,
                DisplayName = BrowserSiteTemplates.DisplayNameForUrl(explicitUrl),
            };
        }

        // 2. Spoken intent wins, then what the user taught us.
        var effective = DestinationIntent.Any;
        var intentSource = DestinationSource.None;
        if (evidence.SpokenIntent != DestinationIntent.Any)
        {
            effective = evidence.SpokenIntent;
            intentSource = DestinationSource.ExplicitIntent;
        }
        else if (parsedIntent != DestinationIntent.Any)
        {
            effective = parsedIntent;
            intentSource = DestinationSource.ExplicitIntent;
        }
        else if (evidence.LearnedIntent != DestinationIntent.Any)
        {
            effective = evidence.LearnedIntent;
            intentSource = DestinationSource.LearnedPreference;
        }

        var url = evidence.WebUrl;
        if (string.IsNullOrWhiteSpace(url) && CommandRouter.TryCommonSiteUrl(query, out var knownUrl))
        {
            url = knownUrl;
        }

        if (effective == DestinationIntent.Browser)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return new OpenDestination { Kind = DestinationKind.Unresolved, Intent = DestinationIntent.Browser, Source = intentSource, Query = query };
            }
            return new OpenDestination
            {
                Kind = DestinationKind.Url,
                Intent = DestinationIntent.Browser,
                Source = intentSource,
                Query = query,
                Url = url!,
                DisplayName = BrowserSiteTemplates.DisplayNameForUrl(url!),
            };
        }

        var hasWindow = !string.IsNullOrWhiteSpace(evidence.RunningWindowTitle);
        var hasApp = !string.IsNullOrWhiteSpace(evidence.InstalledAppName);

        if (effective == DestinationIntent.App)
        {
            if (hasApp)
            {
                return new OpenDestination
                {
                    Kind = DestinationKind.App,
                    Intent = DestinationIntent.App,
                    Source = DestinationSource.InstalledApp,
                    Query = query,
                    MatchedName = evidence.InstalledAppName!,
                    DisplayName = evidence.InstalledAppName!,
                };
            }
            if (hasWindow)
            {
                return new OpenDestination
                {
                    Kind = DestinationKind.App,
                    Intent = DestinationIntent.App,
                    Source = DestinationSource.RunningWindow,
                    Query = query,
                    MatchedName = evidence.RunningWindowTitle!,
                    DisplayName = evidence.RunningWindowTitle!,
                };
            }
            // The user asked for the app; never silently substitute the web.
            return new OpenDestination { Kind = DestinationKind.Unresolved, Intent = DestinationIntent.App, Source = intentSource, Query = query };
        }

        // 3. Machine evidence: running window, then installed app, then web.
        if (hasWindow)
        {
            return new OpenDestination
            {
                Kind = DestinationKind.App,
                Intent = DestinationIntent.App,
                Source = DestinationSource.RunningWindow,
                Query = query,
                MatchedName = evidence.RunningWindowTitle!,
                DisplayName = evidence.RunningWindowTitle!,
            };
        }
        if (hasApp)
        {
            return new OpenDestination
            {
                Kind = DestinationKind.App,
                Intent = DestinationIntent.App,
                Source = DestinationSource.InstalledApp,
                Query = query,
                MatchedName = evidence.InstalledAppName!,
                DisplayName = evidence.InstalledAppName!,
            };
        }
        if (!string.IsNullOrWhiteSpace(url))
        {
            return new OpenDestination
            {
                Kind = DestinationKind.Url,
                Intent = DestinationIntent.Browser,
                Source = DestinationSource.WebFallback,
                Query = query,
                Url = url!,
                DisplayName = BrowserSiteTemplates.DisplayNameForUrl(url!),
            };
        }

        return new OpenDestination { Kind = DestinationKind.Unresolved, Query = query };
    }

    /// <summary>True when the target is already an http(s) URL or a bare domain like "github.com".</summary>
    public static bool TryExplicitUrl(string? raw, out string url)
    {
        url = string.Empty;
        var s = Clean(raw);
        if (s.Length == 0) return false;
        if (BrowserUrlPolicy.TryNormalizeHttpUrl(s, out url)) return true;
        if (LooksLikeDomain(s) && BrowserUrlPolicy.TryNormalizeHttpUrl("https://" + s, out var withScheme))
        {
            url = withScheme;
            return true;
        }
        return false;
    }

    private static bool LooksLikeDomain(string raw)
    {
        if (raw.Any(char.IsWhiteSpace)) return false;
        var lower = raw.ToLowerInvariant();
        if (lower.EndsWith(".exe") || lower.EndsWith(".lnk") || lower.EndsWith(".bat") || lower.EndsWith(".cmd")) return false;
        var dot = lower.LastIndexOf('.');
        if (dot <= 0 || dot == lower.Length - 1) return false;
        var tld = lower.Substring(dot + 1);
        return tld.Length is >= 2 and <= 24 && tld.All(char.IsLetter);
    }

    private static string Clean(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().Trim('"', '\'').Trim();
        return Spaces.Replace(value, " ").Trim();
    }

    private static string StripArticle(string value)
    {
        if (value.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && value.Length > 4)
        {
            return value.Substring(4).Trim();
        }
        return value;
    }
}
