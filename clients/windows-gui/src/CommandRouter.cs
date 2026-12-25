using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

public enum RouteKind
{
    /// <summary>Handled locally (UIA/system/personal command) with no model call.</summary>
    Local,
    /// <summary>Needs screen vision (multi-step, ambiguous UI, screen questions).</summary>
    Vision,
    /// <summary>No vision key: forward to the local engine brain.</summary>
    Engine,
}

public sealed class RouteDecision
{
    public RouteKind Kind { get; init; }
    /// <summary>stop, personal, open, focus, click, scroll, press, type, screen_question, task, engine...</summary>
    public string Intent { get; init; } = "task";
    public string Target { get; init; } = "";
    public string Reason { get; init; } = "";
    /// <summary>For "open": an explicit spoken hint ("in the browser", "the app") or Any.</summary>
    public DestinationIntent Destination { get; init; } = DestinationIntent.Any;
}

/// <summary>
/// Smart command router (DeskDive-style): simple UIA/system commands and
/// personal voice commands are resolved locally in microseconds, while
/// multi-step, compound or ambiguous UI requests are reserved for the vision
/// model. Pure string logic so it can be unit-tested without UI state.
/// </summary>
public static class CommandRouter
{
    private static readonly Regex ScrollPattern = new(
        @"^(?:scroll|page)\s+(up|down)(?:\s+(\d{1,2}|a\s+lot|a\s+little|a\s+bit|a\s+few|one|two|three|four|five|six|seven|eight|nine|ten))?(?:\s+(?:lines?|notches?|steps?|pages?|screens?))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WebSearchPattern = new(
        @"^(?:(?:search|look\s+up)\s+(?:(?:the\s+web|the\s+internet)\s+)?(?:(google|youtube|amazon|github|bing|duckduckgo|wikipedia)\s+)?(?:for\s+)?|(google|youtube|amazon|github|bing|duckduckgo|wikipedia)\s+)(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GoToPattern = new(
        @"^(?:go\s+to|goto|visit|take\s+me\s+to|navigate(?:\s+to)?)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PlayPattern = new(
        @"^(?:play|put\s+on|listen\s+to)\s+(.+?)(?:\s+on\s+(youtube|spotify|soundcloud|apple\s+music)\b)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SearchCommandConjunctionPattern = new(
        @"(?:;|\bthen\b|\band\s+(?:then\s+)?(?:open|launch|start|focus|switch|scroll|press|type|click|write|fill|go|search|visit|play|put\s+on|listen\s+to|pause|mute|maximize|minimize|close|show|hide|read|take|use|select|copy|paste)\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    // Short spoken phrases that map straight to a native key combo with no model call.
    private static readonly Dictionary<string, string> ShortcutPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["play"] = "media_play_pause",
        ["pause"] = "media_play_pause",
        ["play pause"] = "media_play_pause",
        ["play/pause"] = "media_play_pause",
        ["toggle play"] = "media_play_pause",
        ["toggle music"] = "media_play_pause",
        ["pause music"] = "media_play_pause",
        ["pause the music"] = "media_play_pause",
        ["pause video"] = "media_play_pause",
        ["pause the video"] = "media_play_pause",
        ["resume"] = "media_play_pause",
        ["resume music"] = "media_play_pause",
        ["resume video"] = "media_play_pause",
        ["next track"] = "media_next",
        ["next song"] = "media_next",
        ["next music"] = "media_next",
        ["skip track"] = "media_next",
        ["skip song"] = "media_next",
        ["skip music"] = "media_next",
        ["previous track"] = "media_prev",
        ["previous song"] = "media_prev",
        ["prev track"] = "media_prev",
        ["prev song"] = "media_prev",
        ["last track"] = "media_prev",
        ["last song"] = "media_prev",
        ["restart song"] = "media_prev",
        ["stop music"] = "media_stop",
        ["stop the music"] = "media_stop",
        ["stop playback"] = "media_stop",
        ["stop video"] = "media_stop",
        ["mute"] = "volume_mute",
        ["unmute"] = "volume_mute",
        ["mute sound"] = "volume_mute",
        ["mute the sound"] = "volume_mute",
        ["mute audio"] = "volume_mute",
        ["mute volume"] = "volume_mute",
        ["volume up"] = "volume_up",
        ["turn volume up"] = "volume_up",
        ["turn up the volume"] = "volume_up",
        ["turn the volume up"] = "volume_up",
        ["increase volume"] = "volume_up",
        ["increase the volume"] = "volume_up",
        ["louder"] = "volume_up",
        ["volume down"] = "volume_down",
        ["turn volume down"] = "volume_down",
        ["turn down the volume"] = "volume_down",
        ["turn the volume down"] = "volume_down",
        ["decrease volume"] = "volume_down",
        ["decrease the volume"] = "volume_down",
        ["lower volume"] = "volume_down",
        ["lower the volume"] = "volume_down",
        ["quieter"] = "volume_down",
        ["maximize"] = "win+up",
        ["maximize window"] = "win+up",
        ["maximize the window"] = "win+up",
        ["maximise"] = "win+up",
        ["maximise window"] = "win+up",
        ["maximise the window"] = "win+up",
        ["minimize"] = "win+down",
        ["minimize window"] = "win+down",
        ["minimize the window"] = "win+down",
        ["minimise"] = "win+down",
        ["minimise window"] = "win+down",
        ["minimise the window"] = "win+down",
        ["restore window"] = "win+down",
        ["restore the window"] = "win+down",
        ["snap left"] = "win+left",
        ["snap window left"] = "win+left",
        ["snap the window left"] = "win+left",
        ["move window left"] = "win+left",
        ["snap right"] = "win+right",
        ["snap window right"] = "win+right",
        ["snap the window right"] = "win+right",
        ["move window right"] = "win+right",
        ["show desktop"] = "win+d",
        ["go to desktop"] = "win+d",
        ["task view"] = "win+tab",
        ["show task view"] = "win+tab",
        ["switch window"] = "alt+tab",
        ["switch windows"] = "alt+tab",
        ["next window"] = "alt+tab",
        ["cycle windows"] = "alt+tab",
        ["close window"] = "alt+f4",
        ["close the window"] = "alt+f4",
        ["close this window"] = "alt+f4",
        ["close app"] = "alt+f4",
        ["close the app"] = "alt+f4",
        ["close this app"] = "alt+f4",
        ["close application"] = "alt+f4",
        ["new tab"] = "ctrl+t",
        ["open new tab"] = "ctrl+t",
        ["open a new tab"] = "ctrl+t",
        ["close tab"] = "ctrl+w",
        ["close the tab"] = "ctrl+w",
        ["close this tab"] = "ctrl+w",
        ["reload"] = "f5",
        ["reload page"] = "f5",
        ["reload the page"] = "f5",
        ["refresh"] = "f5",
        ["refresh page"] = "f5",
        ["refresh the page"] = "f5",
        ["full screen"] = "f11",
        ["fullscreen"] = "f11",
        ["toggle fullscreen"] = "f11",
        // Browser navigation and page controls.
        ["go back"] = "alt+left",
        ["back"] = "alt+left",
        ["go back a page"] = "alt+left",
        ["back a page"] = "alt+left",
        ["go forward"] = "alt+right",
        ["forward a page"] = "alt+right",
        ["find"] = "ctrl+f",
        ["find on page"] = "ctrl+f",
        ["find in page"] = "ctrl+f",
        ["find on this page"] = "ctrl+f",
        ["search this page"] = "ctrl+f",
        ["search on this page"] = "ctrl+f",
        ["open find"] = "ctrl+f",
        ["open find bar"] = "ctrl+f",
        ["show find bar"] = "ctrl+f",
        ["next tab"] = "ctrl+tab",
        ["go to next tab"] = "ctrl+tab",
        ["switch to next tab"] = "ctrl+tab",
        ["previous tab"] = "ctrl+shift+tab",
        ["prev tab"] = "ctrl+shift+tab",
        ["last tab"] = "ctrl+shift+tab",
        ["go to previous tab"] = "ctrl+shift+tab",
        ["switch to previous tab"] = "ctrl+shift+tab",
        ["switch to prev tab"] = "ctrl+shift+tab",
        ["reopen closed tab"] = "ctrl+shift+t",
        ["restore tab"] = "ctrl+shift+t",
        ["zoom in"] = "ctrl+equals",
        ["zoom out"] = "ctrl+minus",
        ["reset zoom"] = "ctrl+0",
        ["undo"] = "ctrl+z",
        ["undo that"] = "ctrl+z",
        ["undo it"] = "ctrl+z",
        ["undo this"] = "ctrl+z",
        ["redo"] = "ctrl+y",
        // Editing and standard app shortcuts.
        ["copy"] = "ctrl+c",
        ["cut"] = "ctrl+x",
        ["paste"] = "ctrl+v",
        ["select all"] = "ctrl+a",
        ["save"] = "ctrl+s",
        ["save as"] = "ctrl+shift+s",
        ["print"] = "ctrl+p",
        ["open file"] = "ctrl+o",
        ["new window"] = "ctrl+n",
        ["open new window"] = "ctrl+n",
        ["open a new window"] = "ctrl+n",
        ["new private window"] = "ctrl+shift+n",
        ["new incognito window"] = "ctrl+shift+n",
        ["open private window"] = "ctrl+shift+n",
        ["open incognito window"] = "ctrl+shift+n",
        ["private window"] = "ctrl+shift+n",
        ["incognito window"] = "ctrl+shift+n",
        ["home page"] = "alt+home",
        ["open home page"] = "alt+home",
        ["go to home page"] = "alt+home",
        ["browser home"] = "alt+home",
        ["show downloads"] = "ctrl+j",
        ["browser downloads"] = "ctrl+j",
        ["downloads page"] = "ctrl+j",
        ["open downloads page"] = "ctrl+j",
        ["find next"] = "f3",
        ["next match"] = "f3",
        ["find previous"] = "shift+f3",
        ["previous match"] = "shift+f3",
        ["rename"] = "f2",
        ["rename file"] = "f2",
        ["rename item"] = "f2",
        ["paste plain"] = "ctrl+shift+v",
        ["paste as plain text"] = "ctrl+shift+v",
        ["paste without formatting"] = "ctrl+shift+v",
        // Desktop and shell shortcuts.
        ["next desktop"] = "win+ctrl+right",
        ["switch to next desktop"] = "win+ctrl+right",
        ["previous desktop"] = "win+ctrl+left",
        ["switch to previous desktop"] = "win+ctrl+left",
        ["minimize all"] = "win+m",
        ["minimize all windows"] = "win+m",
        ["hide all windows"] = "win+m",
        ["file explorer"] = "win+e",
        ["open file explorer"] = "win+e",
        ["open explorer"] = "win+e",
        ["run dialog"] = "win+r",
        ["open run dialog"] = "win+r",
        ["open run"] = "win+r",
        ["windows settings"] = "win+i",
        ["open windows settings"] = "win+i",
        ["system settings"] = "win+i",
        ["open system settings"] = "win+i",
        ["task manager"] = "ctrl+shift+esc",
        ["open task manager"] = "ctrl+shift+esc",
        ["screenshot"] = "win+shift+s",
        ["take screenshot"] = "win+shift+s",
        ["take a screenshot"] = "win+shift+s",
        ["capture screen"] = "win+shift+s",
        ["clipboard history"] = "win+v",
        ["show clipboard history"] = "win+v",
        ["open clipboard history"] = "win+v",
        ["emoji picker"] = "win+period",
        ["emoji keyboard"] = "win+period",
        ["open emoji"] = "win+period",
        ["quick settings"] = "win+a",
        ["action center"] = "win+a",
        ["notification center"] = "win+n",
        ["show notifications"] = "win+n",
        // System controls.
        ["lock screen"] = "win+l",
        ["lock computer"] = "win+l",
        ["lock pc"] = "win+l",
        ["lock windows"] = "win+l",
    };

    private static readonly Dictionary<string, string> CommonSites = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://www.youtube.com",
        ["google"] = "https://www.google.com",
        ["gmail"] = "https://mail.google.com",
        ["github"] = "https://github.com",
        ["twitter"] = "https://twitter.com",
        ["x"] = "https://x.com",
        ["reddit"] = "https://www.reddit.com",
        ["wikipedia"] = "https://www.wikipedia.org",
        ["netflix"] = "https://www.netflix.com",
        ["whatsapp"] = "https://web.whatsapp.com",
        ["linkedin"] = "https://www.linkedin.com",
        ["amazon"] = "https://www.amazon.com",
        ["spotify"] = "https://open.spotify.com",
        ["maps"] = "https://www.google.com/maps",
        ["google maps"] = "https://www.google.com/maps",
        ["drive"] = "https://drive.google.com",
        ["google drive"] = "https://drive.google.com",
        ["chatgpt"] = "https://chatgpt.com",
        ["instagram"] = "https://www.instagram.com",
        ["facebook"] = "https://www.facebook.com",
        ["twitch"] = "https://www.twitch.tv",
        ["stackoverflow"] = "https://stackoverflow.com",
        ["stack overflow"] = "https://stackoverflow.com",
        ["openai"] = "https://openai.com",
        ["calendar"] = "https://calendar.google.com",
        ["google calendar"] = "https://calendar.google.com",
        ["docs"] = "https://docs.google.com",
        ["google docs"] = "https://docs.google.com",
        ["sheets"] = "https://docs.google.com/spreadsheets",
        ["google sheets"] = "https://docs.google.com/spreadsheets",
        ["slides"] = "https://docs.google.com/presentation",
        ["google slides"] = "https://docs.google.com/presentation",
        ["outlook"] = "https://outlook.live.com",
        ["discord"] = "https://discord.com/app",
        ["telegram"] = "https://web.telegram.org",
        ["pinterest"] = "https://www.pinterest.com",
        ["tiktok"] = "https://www.tiktok.com",
        ["medium"] = "https://medium.com",
        ["notion"] = "https://www.notion.so",
        ["figma"] = "https://www.figma.com",
        ["canva"] = "https://www.canva.com",
        ["teams"] = "https://teams.microsoft.com",
        ["microsoft teams"] = "https://teams.microsoft.com",
        ["zoom"] = "https://zoom.us",
        ["meet"] = "https://meet.google.com",
        ["google meet"] = "https://meet.google.com",
        ["translate"] = "https://translate.google.com",
        ["google translate"] = "https://translate.google.com",
        ["keep"] = "https://keep.google.com",
        ["google keep"] = "https://keep.google.com",
        ["photos"] = "https://photos.google.com",
        ["google photos"] = "https://photos.google.com",
        ["bing"] = "https://www.bing.com",
        ["duckduckgo"] = "https://duckduckgo.com",
        ["threads"] = "https://www.threads.net",
        ["bluesky"] = "https://bsky.app",
        ["trello"] = "https://trello.com",
        ["slack"] = "https://app.slack.com",
        ["dropbox"] = "https://www.dropbox.com",
        ["onedrive"] = "https://onedrive.live.com",
    };

    private static readonly Regex PressPattern = new(
        @"^(?:press|hit|tap|key)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TypePattern = new(
        @"^type\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FocusPattern = new(
        @"^(?:focus|switch to|switch)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ClickPattern = new(
        @"^click\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OpenPattern = new(
        @"^(?:open|launch|start|navigate(?:\s+to)?)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CompoundPattern = new(
        @"(?i)(\s+and\s+|\s+then\s+|\s*&\s*|\s+after\s+(that\s+)?|\s+play\s+|\s+search\s+|\s+type\s+|\s+click\s+|\s+scroll\s+|\s+press\s+|\s+write\s+|\s+fill\s+|\s+into\s+|\s+in\s+the\s+|\s+on\s+the\s+|\s+in\s+|\s+to\s+)",
        RegexOptions.Compiled);

    private static readonly string[] ScreenQuestionPhrases =
    {
        "what do you see", "what did you see", "what can you see",
        "what's on my screen", "what is on my screen", "whats on my screen",
        "what's on the screen", "what is on the screen",
        "describe my screen", "describe the screen", "describe what",
        "explain this", "explain what", "summarize", "summarise", "translate",
        "what does this say", "what is this", "what's this", "whats this",
        "tell me what", "what am i looking at", "what's in front", "what is in front",
    };

    private static readonly string[] QuestionStarts =
    {
        "what ", "why ", "how ", "who ", "where ", "when ", "which ",
        "is there", "are there", "can you tell",
    };

    public static RouteDecision Route(string? input, bool hasGeminiKey, Func<string, bool>? hasPersonalCommand = null)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return new RouteDecision { Kind = RouteKind.Engine, Intent = "empty", Reason = "empty input" };
        }

        // Spoken commands often end with a sentence period/question mark; strip
        // it for pattern matching but keep dictation payloads verbatim.
        var routeText = TypePattern.IsMatch(text) ? text : TrimTerminalPunctuation(text);
        var lower = routeText.ToLowerInvariant();

        // Core built-ins always stay local and take priority over user phrases.
        if (lower is "stop" or "cancel" or "stop everything")
            return Local("stop", "");
        if (lower is "show numbers")
            return Local("show_numbers", "");
        if (lower is "hide numbers")
            return Local("hide_numbers", "");
        if (lower is "clear region")
            return Local("clear_region", "");
        if (lower is "click here")
            return Local("click_here", "");
        if (lower is "read screen" or "read window text" or "read my screen" or "read the screen"
            or "read screen text" or "copy screen text" or "copy text from screen"
            or "copy the screen text" or "what text is on screen" or "what text is on my screen"
            or "what's written on screen" or "what is written on screen")
            return Local("read_screen", "");

        // User-defined spoken phrases run before generic parsing so they can
        // shadow simple "open ..." / "focus ..." patterns.
        if (hasPersonalCommand != null && hasPersonalCommand(text))
            return Local("personal", text);

        // VoxClick's own windows, settings pages, theme, mode and voice controls.
        if (VoiceAppCommands.TryRoute(routeText, out var appCommand))
            return appCommand;

        if (ShortcutPhrases.TryGetValue(CollapseSpaces(lower).TrimEnd('.', '!', '?'), out var shortcutKey))
            return Local("press", shortcutKey);

        var scroll = ScrollPattern.Match(lower);
        if (scroll.Success)
        {
            var target = scroll.Groups[2].Success
                ? $"{scroll.Groups[1].Value} {ScrollAmount(scroll.Groups[2].Value)}"
                : scroll.Groups[1].Value;
            return Local("scroll", target);
        }

        var search = WebSearchPattern.Match(routeText);
        if (search.Success)
        {
            var query = Unquote(search.Groups[3].Value);
            if (query.Length > 0 && !SearchCommandConjunctionPattern.IsMatch(query) &&
                !ConversationContext.IsContextDependent(routeText))
            {
                var engine = search.Groups[1].Success
                    ? search.Groups[1].Value
                    : search.Groups[2].Success ? search.Groups[2].Value : "google";
                return Local("open", BuildSearchUrl(engine, query));
            }
        }

        var goTo = GoToPattern.Match(routeText);
        if (goTo.Success)
        {
            var dest = Unquote(goTo.Groups[1].Value);
            if (dest.Length > 0 && !IsCompound(dest) && TryCommonSiteUrl(dest, out var siteUrl))
            {
                return Local("open", siteUrl);
            }
        }

        // "play <anything>" opens the search/player URL for the named site
        // (default YouTube). This is a general semantic rule, not per-song code.
        var play = PlayPattern.Match(routeText);
        if (play.Success)
        {
            var query = Unquote(play.Groups[1].Value);
            var site = play.Groups[2].Success ? play.Groups[2].Value : "youtube";
            if (query.Length > 0 && !SearchCommandConjunctionPattern.IsMatch(query) &&
                !ConversationContext.IsContextDependent(routeText))
            {
                return Local("open", BuildSearchUrl(site, query));
            }
        }

        var press = PressPattern.Match(routeText);
        if (press.Success)
        {
            var key = Unquote(press.Groups[1].Value);
            if (key.Length > 0 && DynamicAgent.TryParseKeyCombo(key, out _, out _, out _, out _))
                return Local("press", key);
        }

        var type = TypePattern.Match(text);
        if (type.Success)
        {
            var payload = Unquote(type.Groups[1].Value);
            if (payload.Length > 0 && payload.Length <= 200 && !IsCompound(payload) &&
                !payload.Contains(" in ", StringComparison.OrdinalIgnoreCase) &&
                !payload.Contains(" on ", StringComparison.OrdinalIgnoreCase) &&
                !payload.Contains(" into ", StringComparison.OrdinalIgnoreCase))
            {
                return Local("type", payload);
            }
        }

        var focus = FocusPattern.Match(routeText);
        if (focus.Success)
        {
            var window = Unquote(focus.Groups[1].Value);
            if (window.Length > 0 && !IsCompound(window) &&
                !ConversationContext.IsContextDependent(routeText))
                return Local("focus", window);
        }

        var click = ClickPattern.Match(routeText);
        if (click.Success)
        {
            var label = Unquote(click.Groups[1].Value);
            if (label.StartsWith("on ", StringComparison.OrdinalIgnoreCase))
            {
                label = label.Substring(3).Trim();
            }
            if (label.Length > 0 && !IsCompound(label) &&
                !ConversationContext.IsContextDependent(routeText))
                return Local("click", label);
        }

        var open = OpenPattern.Match(routeText);
        if (open.Success)
        {
            var rawTarget = Unquote(open.Groups[1].Value);
            DestinationResolver.TryParseIntent(rawTarget, out var target, out var destination);
            if (target.Length > 0 && !IsCompound(target) &&
                !ConversationContext.IsContextDependent(routeText))
                return Local("open", target, destination);
        }

        if (IsScreenQuestion(text))
        {
            return new RouteDecision
            {
                Kind = RouteKind.Vision,
                Intent = "screen_question",
                Target = text,
                Reason = "question about the screen",
            };
        }

        return hasGeminiKey
            ? new RouteDecision
            {
                Kind = RouteKind.Vision,
                Intent = "task",
                Target = text,
                Reason = "multi-step or ambiguous task",
            }
            : new RouteDecision
            {
                Kind = RouteKind.Engine,
                Intent = "engine",
                Target = text,
                Reason = "no vision key",
            };
    }

    /// <summary>True when the text asks for more than one step (needs vision, not a local fast path).</summary>
    public static bool IsCompound(string? text) =>
        !string.IsNullOrEmpty(text) && CompoundPattern.IsMatch(text);

    private static readonly Regex LocalSplitPattern = new(
        @"\s*(?:,|;|\band then\b|\bthen\b|\band\b)\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Splits a simple chain like "open notepad and open calculator" into
    /// separate local routes so it runs without a vision round trip. Returns
    /// false unless every part is a simple, side-effecting local command.
    /// </summary>
    public static bool TrySplitLocal(
        string? input,
        bool hasGeminiKey,
        Func<string, bool>? hasPersonalCommand,
        out List<RouteDecision> decisions)
    {
        decisions = new List<RouteDecision>();
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) return false;

        var parts = LocalSplitPattern.Split(text)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToArray();
        if (parts.Length < 2) return false;

        foreach (var part in parts)
        {
            var decision = Route(part, hasGeminiKey, hasPersonalCommand);
            if (decision.Kind != RouteKind.Local) return false;
            // "type" is greedy dictation: "type hello and open notepad" may
            // mean typing the whole tail, so type-first chains stay on the planner.
            if (decisions.Count == 0 && decision.Intent == "type") return false;
            // Stateful or screen-wide built-ins stay single-command.
            if (decision.Intent is "stop" or "show_numbers" or "hide_numbers" or "clear_region" or "read_screen" or "click_here")
            {
                return false;
            }
            decisions.Add(decision);
        }

        return decisions.Count >= 2;
    }

    /// <summary>
    /// Mixed sentence routing: returns the leading local commands and the
    /// unmatched remainder for the planner. "open notepad and summarize this
    /// page" -> ([open notepad], "summarize this page"). Returns false when
    /// no leading local command matches or the phrase starts with "type".
    /// </summary>
    public static bool TrySplitPartialLocal(
        string? input,
        bool hasGeminiKey,
        Func<string, bool>? hasPersonalCommand,
        out List<RouteDecision> decisions,
        out string remainder)
    {
        decisions = new List<RouteDecision>();
        remainder = string.Empty;
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0) return false;

        var rawParts = LocalSplitPattern.Split(text)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToArray();
        if (rawParts.Length < 2) return false;

        var cursor = 0;
        for (var i = 0; i < rawParts.Length; i++)
        {
            var part = rawParts[i];
            var start = text.IndexOf(part, cursor, StringComparison.Ordinal);
            if (start < 0) start = cursor;
            cursor = start + part.Length;

            var decision = Route(part, hasGeminiKey, hasPersonalCommand);
            if (decision.Kind != RouteKind.Local)
            {
                remainder = text.Substring(start).Trim();
                break;
            }
            if (decisions.Count == 0 && decision.Intent == "type") return false;
            if (decision.Intent is "stop" or "show_numbers" or "hide_numbers" or "clear_region" or "read_screen" or "click_here")
            {
                return false;
            }
            decisions.Add(decision);
        }

        if (decisions.Count == 0) return false;
        if (remainder.Length == 0)
        {
            remainder = text.Substring(cursor).Trim();
        }
        return remainder.Length > 0;
    }

    public static bool IsScreenQuestion(string? text)
    {
        var t = (text ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Length == 0) return false;
        foreach (var phrase in ScreenQuestionPhrases)
        {
            if (t.Contains(phrase, StringComparison.Ordinal)) return true;
        }
        foreach (var start in QuestionStarts)
        {
            if (t.StartsWith(start, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static RouteDecision Local(string intent, string target, DestinationIntent destination = DestinationIntent.Any) => new()
    {
        Kind = RouteKind.Local,
        Intent = intent,
        Target = target,
        Reason = "local fast path",
        Destination = destination,
    };

    /// <summary>Normalizes a spoken scroll amount ("a lot" -&gt; 6, "three" -&gt; 3).</summary>
    public static int ScrollAmount(string? raw)
    {
        var s = CollapseSpaces((raw ?? string.Empty).Trim().ToLowerInvariant());
        if (int.TryParse(s, out var n)) return Math.Clamp(n, 1, 20);
        return s switch
        {
            "a lot" => 6,
            "a few" => 3,
            "a little" or "a bit" => 1,
            "one" => 1,
            "two" => 2,
            "three" => 3,
            "four" => 4,
            "five" => 5,
            "six" => 6,
            "seven" => 7,
            "eight" => 8,
            "nine" => 9,
            "ten" => 10,
            _ => 1,
        };
    }

    /// <summary>Builds a search URL from the shared browser site template table.</summary>
    public static string BuildSearchUrl(string? engine, string query) =>
        BrowserSiteTemplates.BuildSearchUrl(engine, query);

    /// <summary>
    /// Turns "youtube" or "github.com" into an https URL; false when the text
    /// is not a known site name or a domain.
    /// </summary>
    public static bool TryCommonSiteUrl(string? raw, out string url)
    {
        url = string.Empty;
        var s = (raw ?? string.Empty).Trim().TrimEnd('.', '/');
        if (s.Length == 0) return false;
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = s;
            return true;
        }
        var lower = CollapseSpaces(s.ToLowerInvariant());
        if (CommonSites.TryGetValue(lower, out var known))
        {
            url = known;
            return true;
        }
        if (lower.Length > 3 && !lower.Contains(' ') && lower.Contains('.'))
        {
            url = "https://" + s;
            return true;
        }
        return false;
    }

    private static string TrimTerminalPunctuation(string value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        while (trimmed.Length > 0 && trimmed[^1] is '.' or '!' or '?' or '。' or '！' or '？')
        {
            trimmed = trimmed[..^1].TrimEnd();
        }
        return trimmed;
    }

    private static string CollapseSpaces(string value) =>
        WhitespacePattern.Replace(value ?? string.Empty, " ").Trim();

    private static string Unquote(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            value = value.Substring(1, value.Length - 2).Trim();
        }
        return value;
    }
}
