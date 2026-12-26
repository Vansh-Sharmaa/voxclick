using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoxClick.Windows;

/// <summary>One point of a drag/freehand stroke in screenshot pixels.</summary>
public sealed class AgentPoint
{
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>One structured step returned by the vision model.</summary>
public sealed class AgentAction
{
    public string Transcript { get; set; } = "";
    public string Reply { get; set; } = "";
    public string Type { get; set; } = "";
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? X2 { get; set; }
    public int? Y2 { get; set; }
    public List<AgentPoint>? Points { get; set; }
    public int? Element { get; set; }
    public string? ElementName { get; set; }
    public string? Text { get; set; }
    public string? Key { get; set; }
    public string? Direction { get; set; }
    public string? Target { get; set; }
    public string? Command { get; set; }
    public string? Operation { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? Condition { get; set; }
    public int? TimeoutMs { get; set; }
    public string? Arguments { get; set; }
}

/// <summary>
/// Pure parsing and safety rules for the autonomous vision agent loop
/// (RunDynamicAiAction): splitting the model's REPLY/action reply, reading a
/// CLICK, mapping key names, and spotting destructive PowerShell commands.
/// Kept free of UI state so they can be unit-tested.
/// </summary>
public static class DynamicAgent
{
    // Commands that can delete or change the machine: these always ask first.
    private static readonly Regex Destructive = new(
        @"(?i)(\b(remove-item|remove-itemproperty|clear-item|clear-content|remove-appxpackage|uninstall-package|stop-process|spps|taskkill|stop-computer|restart-computer|shutdown|format-volume|clear-disk|remove-partition|remove-psdrive|set-executionpolicy|bcdedit|diskpart|takeown)\b|(?<![\w-])(rm|ri|rd|rmdir|del|erase|kill|format)(?![\w-])|reg\s+delete|net\s+user|sc\s+delete|remove-item\s+-recurse|>\s*[A-Za-z]:\\)",
        RegexOptions.Compiled);

    public static bool IsDestructive(string command) => Destructive.IsMatch(command ?? string.Empty);

    // Shell commands that can execute hidden/encoded code, fetch payloads,
    // alter security settings or touch accounts. Never treated as harmless
    // even when the user set approvals to "never".
    private static readonly Regex HighRiskShell = new(
        @"(?i)((?<!\w)-(?:e|ec|enc|encodedcommand)(?!\w)|frombase64string|invoke-expression|\biex\b|downloadstring|downloadfile|invoke-webrequest|invoke-restmethod|start-bitstransfer|\bcurl\b|\bwget\b|certutil|bitsadmin|mshta|wscript|cscript|reg\s+(?:add|delete|import|load|restore)|schtasks|sc\s+(?:create|config|delete|stop|start)|new-service|set-service|stop-service|disable-[a-z]+|enable-[a-z]+|net\s+(?:user|localgroup)|add-localgroupmember|set-mppreference|clear-eventlog|wevtutil|vssadmin|wbadmin|\bcipher\b|icacls|\battrib\b|set-itemproperty|new-itemproperty|remove-itemproperty|scriptblock|invoke-command|start-process[^\r\n]*(?:-verb\s+runas|https?://)|set-executionpolicy|bcdedit|diskpart|takeown|format-volume|clear-disk|remove-partition|restart-computer|stop-computer|shutdown|remove-item\s+[^\r\n]*\*|\|\s*(?:iex|invoke-expression|powershell|cmd))",
        RegexOptions.Compiled);

    public static bool IsHighRiskShell(string? command) => HighRiskShell.IsMatch(command ?? string.Empty);

    /// <summary>
    /// Splits the model's reply into its status line ("REPLY: ...") and the one
    /// action that follows. Markdown fences and blank lines are ignored. A reply
    /// that is only "REPLY: ..." leaves the command empty: nothing to run.
    /// </summary>
    public static (string Reply, string Command) Parse(string? raw)
    {
        var text = raw ?? string.Empty;
        var lines = text.Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith("```", StringComparison.Ordinal))
            .ToArray();

        var reply = string.Empty;
        var command = text;
        if (lines.Length > 0 && lines[0].StartsWith("REPLY:", StringComparison.OrdinalIgnoreCase))
        {
            reply = lines[0].Substring(6).Trim();
            command = string.Join("\n", lines.Skip(1)).Trim();
        }

        command = command.Trim().Trim('`').Trim();
        if (command.StartsWith("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            command = StripPowerShellPrefix(command.Substring("powershell.exe".Length));
        }
        else if (command.StartsWith("powershell", StringComparison.OrdinalIgnoreCase))
        {
            command = StripPowerShellPrefix(command.Substring("powershell".Length));
        }

        return (reply, command.Trim());
    }

    /// <summary>
    /// Removes what follows a "powershell"/"powershell.exe" prefix: an optional
    /// colon and the usual flags (-NoProfile, -Command, ...), leaving the script.
    /// </summary>
    public static string StripPowerShellPrefix(string rest)
    {
        rest = (rest ?? string.Empty).Trim();
        if (rest.StartsWith(":", StringComparison.Ordinal))
        {
            rest = rest.Substring(1).Trim();
        }

        var m = Regex.Match(
            rest,
            @"^(?:(?:-NoProfile|-NonInteractive|-NoLogo|-ExecutionPolicy\s+\S+)\s+)*(?:-(?:Command|c)\s+)?",
            RegexOptions.IgnoreCase);
        if (m.Success && m.Length > 0)
        {
            rest = rest.Substring(m.Length).Trim();
        }

        return rest;
    }

    /// <summary>Parses "CLICK x y" (or "CLICK x,y"); coordinates are screenshot pixels.</summary>
    public static bool TryParseClick(string command, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (command == null || !command.StartsWith("CLICK ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var coords = command.Substring(6).Trim().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        return coords.Length >= 2 && int.TryParse(coords[0], out x) && int.TryParse(coords[1], out y);
    }

    /// <summary>Maps a "KEY ..." name to its SendKeys sequence, or null when unknown.</summary>
    public static string? SendKeysFor(string key)
    {
        return (key ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "enter" or "return" => "{ENTER}",
            "tab" => "{TAB}",
            "escape" or "esc" => "{ESC}",
            "space" => " ",
            "backspace" or "bksp" => "{BACKSPACE}",
            "delete" or "del" => "{DELETE}",
            "up" => "{UP}",
            "down" => "{DOWN}",
            "left" => "{LEFT}",
            "right" => "{RIGHT}",
            "home" => "{HOME}",
            "end" => "{END}",
            "pageup" => "{PGUP}",
            "pagedown" => "{PGDN}",
            "f5" => "{F5}",
            "f11" => "{F11}",
            "ctrl+a" => "^a",
            "ctrl+c" => "^c",
            "ctrl+v" => "^v",
            "ctrl+t" => "^t",
            "ctrl+w" => "^w",
            "ctrl+l" => "^l",
            "ctrl+f" => "^f",
            "ctrl+s" => "^s",
            "alt+tab" => "%{TAB}",
            "alt+f4" => "%{F4}",
            _ => null
        };
    }

    /// <summary>Strict JSON schema for the single-call audio + screen + UIA response.</summary>
    public static object ResponseSchema() => new
    {
        type = "OBJECT",
        properties = new
        {
            reply = new
            {
                type = "STRING",
                description = "Short natural status of what you are doing, or the answer to a question. First field so it streams immediately.",
            },
            transcript = new
            {
                type = "STRING",
                description = "Exact words the user spoke when audio is attached; empty string otherwise.",
            },
            action = new
            {
                type = "OBJECT",
                properties = new
                {
                    type = new
                    {
                        type = "STRING",
                        @enum = new[]
                        {
                            "click", "double_click", "right_click", "hover", "drag", "type", "key",
                            "scroll", "say", "done", "powershell", "open", "focus", "uia", "window",
                            "wait_for", "browser", "integration",
                        },
                    },
                    element = new
                    {
                        type = "INTEGER",
                        description = "Id of the clickable UI element to target from the provided element list.",
                    },
                    elementName = new
                    {
                        type = "STRING",
                        description = "Visible name of the target element when no element id matches.",
                    },
                    x = new
                    {
                        type = "INTEGER",
                        description = "X in screenshot pixels (click/hover/drag start; drag end when x2/y2 are set). For window move/resize use screen pixels.",
                    },
                    y = new
                    {
                        type = "INTEGER",
                        description = "Y in screenshot pixels (click/hover/drag start). For window move/resize use screen pixels.",
                    },
                    x2 = new
                    {
                        type = "INTEGER",
                        description = "Drag end X in screenshot pixels.",
                    },
                    y2 = new
                    {
                        type = "INTEGER",
                        description = "Drag end Y in screenshot pixels.",
                    },
                    points = new
                    {
                        type = "ARRAY",
                        description = "For drag/freehand strokes (for example drawing): ordered points [{x,y}] in screenshot pixels. Overrides x/y/x2/y2.",
                        items = new
                        {
                            type = "OBJECT",
                            properties = new
                            {
                                x = new { type = "INTEGER" },
                                y = new { type = "INTEGER" },
                            },
                            required = new[] { "x", "y" },
                        },
                    },
                    text = new
                    {
                        type = "STRING",
                        description = "Text to type for 'type', the answer for 'say', or the value for uia set_value.",
                    },
                    key = new
                    {
                        type = "STRING",
                        description = "Key or combo for 'key': enter, tab, escape, ctrl+t, ctrl+w, alt+tab, ...",
                    },
                    direction = new
                    {
                        type = "STRING",
                        description = "up/down/left/right for 'scroll' or uia scroll.",
                    },
                    target = new
                    {
                        type = "STRING",
                        description = "App name or URL for 'open', window title for 'focus' or 'window' (empty = active window).",
                    },
                    command = new
                    {
                        type = "STRING",
                        description = "Single PowerShell command when type is 'powershell'.",
                    },
                    operation = new
                    {
                        type = "STRING",
                        description = "For 'uia': invoke, set_value, toggle, check, uncheck, select, expand, collapse, focus, scroll. For 'window': focus, minimize, maximize, restore, close, move, resize. For 'browser': snapshot, click, fill, press, type, read, scroll, navigate, back.",
                    },
                    width = new
                    {
                        type = "INTEGER",
                        description = "Window width in screen pixels for 'window' resize.",
                    },
                    height = new
                    {
                        type = "INTEGER",
                        description = "Window height in screen pixels for 'window' resize.",
                    },
                    condition = new
                    {
                        type = "STRING",
                        description = "For 'wait_for': element, text, window, window_change, or screen_change.",
                    },
                    timeoutMs = new
                    {
                        type = "INTEGER",
                        description = "Optional maximum wait in milliseconds for 'wait_for' (default 3000, max 8000).",
                    },
                    arguments = new
                    {
                        type = "STRING",
                        description = "JSON object of arguments for an 'integration' tool call, for example {\"query\":\"open issues\"}.",
                    },
                },
                required = new[] { "type" },
            },
        },
        required = new[] { "reply", "transcript", "action" },
    };

    /// <summary>
    /// Strict JSON schema for the fast text planner: a short reply plus an
    /// ordered list of steps whose fields mirror the local action IR.
    /// </summary>
    public static object PlanResponseSchema() => new
    {
        type = "OBJECT",
        properties = new
        {
            reply = new
            {
                type = "STRING",
                description = "Very short status line, first field so it streams immediately.",
            },
            steps = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        id = new { type = "STRING", description = "Short unique id, e.g. s1" },
                        action = new
                        {
                            type = "STRING",
                            @enum = new[] { "open", "focus", "click", "type", "key", "scroll", "say", "powershell", "task", "browser", "integration", "done" },
                        },
                        target = new { type = "STRING", description = "App/URL/window/label/tool name for the action" },
                        text = new { type = "STRING", description = "Text for type/say/browser fill, or a natural query" },
                        key = new { type = "STRING", description = "Key combo for action key" },
                        direction = new { type = "STRING", description = "up or down for scroll" },
                        command = new { type = "STRING", description = "PowerShell command for action powershell" },
                        operation = new { type = "STRING", description = "For browser: snapshot, click, fill, press, read, scroll, navigate, back" },
                        arguments = new { type = "STRING", description = "JSON object of arguments for integration tool calls" },
                        dependsOn = new
                        {
                            type = "ARRAY",
                            items = new { type = "STRING" },
                            description = "Ids of steps that must finish first (keyboard/mouse actions usually depend on the open/focus before them).",
                        },
                    },
                    required = new[] { "action" },
                },
            },
        },
        required = new[] { "reply", "steps" },
    };

    /// <summary>Parses a complete planner JSON response (object with steps, array, or one action).</summary>
    public static List<PlanStep> ParsePlanJson(string? raw)
    {
        var result = new List<PlanStep>();
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return result;
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            text = string.Join("\n", text.Replace("\r\n", "\n")
                .Split('\n')
                .Where(l => !l.StartsWith("```", StringComparison.Ordinal))).Trim();
        }

        var objectStart = text.IndexOf('{');
        var arrayStart = text.IndexOf('[');
        try
        {
            if (arrayStart >= 0 && (objectStart < 0 || arrayStart < objectStart) &&
                text.LastIndexOf(']') > arrayStart)
            {
                using var doc = JsonDocument.Parse(text.Substring(arrayStart, text.LastIndexOf(']') - arrayStart + 1));
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    AppendPlanSteps(doc.RootElement, result);
                    return result;
                }
            }

            if (objectStart >= 0 && text.LastIndexOf('}') > objectStart)
            {
                using var doc = JsonDocument.Parse(text.Substring(objectStart, text.LastIndexOf('}') - objectStart + 1));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetProperty(root, "steps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
                    {
                        AppendPlanSteps(stepsEl, result);
                        return result;
                    }
                    if (TryGetProperty(root, "action", out _) || TryGetProperty(root, "type", out _))
                    {
                        var step = ParsePlanStep(root, 0);
                        if (step != null) result.Add(step);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Incomplete or malformed JSON: no steps.
        }

        return result;
    }

    /// <summary>
    /// Incrementally extracts complete step objects from a streaming planner
    /// response. Already emitted steps are not returned again, so each step can
    /// be dispatched as soon as its closing brace arrives.
    /// </summary>
    public static bool TryParseCompletedPlanSteps(
        string? partialJson,
        int alreadyEmitted,
        out List<PlanStep> steps)
        => TryParseCompletedPlanSteps(partialJson, alreadyEmitted, out steps, out _);

    /// <summary>
    /// Incrementally extracts complete step objects from a streaming planner
    /// response. Already emitted objects are not returned again, so each step
    /// can be dispatched as soon as its closing brace arrives. <paramref name="consumedObjects"/>
    /// always advances over complete objects (including malformed ones) so a bad
    /// object is never re-parsed and duplicated on the next chunk.
    /// </summary>
    public static bool TryParseCompletedPlanSteps(
        string? partialJson,
        int alreadyEmitted,
        out List<PlanStep> steps,
        out int consumedObjects)
    {
        steps = new List<PlanStep>();
        consumedObjects = Math.Max(0, alreadyEmitted);
        var text = partialJson ?? string.Empty;
        if (text.Length == 0) return false;

        var objects = ExtractCompletePlanObjects(text, out var defaultTextRoot);
        if (objects.Count > consumedObjects) consumedObjects = objects.Count;
        var startIndex = Math.Max(0, alreadyEmitted);
        if (objects.Count <= startIndex && !defaultTextRoot) return false;

        string? previousId = startIndex > 0 ? PreviousStepId(objects, startIndex - 1) : null;
        for (var i = startIndex; i < objects.Count; i++)
        {
            try
            {
                using var doc = JsonDocument.Parse(objects[i]);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                var step = ParsePlanStep(doc.RootElement, i, previousId);
                if (step != null)
                {
                    steps.Add(step);
                    previousId = step.Id;
                }
            }
            catch (JsonException)
            {
                // Skip a malformed object; the full parse still runs at the end.
            }
        }

        return steps.Count > 0;
    }

    private static string? PreviousStepId(List<string> objects, int index)
    {
        for (var i = index; i >= 0; i--)
        {
            try
            {
                using var doc = JsonDocument.Parse(objects[i]);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var id = (ReadString(root, "id") ?? string.Empty).Trim();
                if (id.Length > 0) return id;
                var action = (ReadString(root, "action") ?? ReadString(root, "type") ?? string.Empty).Trim();
                if (action.Length > 0) return "s" + (i + 1);
            }
            catch (JsonException)
            {
                // Keep scanning backwards for the last usable step id.
            }
        }
        return null;
    }

    private static void AppendPlanSteps(JsonElement array, List<PlanStep> result)
    {
        var index = 0;
        string? previousId = null;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { index++; continue; }
            var step = ParsePlanStep(item, index, previousId);
            if (step != null)
            {
                result.Add(step);
                previousId = step.Id;
            }
            index++;
        }
    }

    private static PlanStep? ParsePlanStep(JsonElement obj, int index, string? previousId = null)
    {
        var action = (ReadString(obj, "action") ?? ReadString(obj, "type") ?? string.Empty)
            .Trim().ToLowerInvariant();
        if (action.Length == 0) return null;
        if (action == "press") action = "key";

        var id = (ReadString(obj, "id") ?? string.Empty).Trim();
        if (id.Length == 0) id = "s" + (index + 1);

        var deps = new List<string>();
        if (TryGetProperty(obj, "dependsOn", out var depsEl) ||
            TryGetProperty(obj, "depends_on", out depsEl))
        {
            if (depsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in depsEl.EnumerateArray())
                {
                    if (d.ValueKind == JsonValueKind.String)
                    {
                        var value = (d.GetString() ?? string.Empty).Trim();
                        if (value.Length > 0) deps.Add(value);
                    }
                }
            }
            else if (depsEl.ValueKind == JsonValueKind.String)
            {
                var value = (depsEl.GetString() ?? string.Empty).Trim();
                if (value.Length > 0) deps.Add(value);
            }
        }
        if (deps.Count == 0 && index > 0 && ActionPlanPolicy.IsInteraction(action))
        {
            var prior = string.IsNullOrWhiteSpace(previousId) ? "s" + index : previousId!;
            deps.Add(prior);
        }

        return new PlanStep
        {
            Id = id,
            Action = action,
            Target = ReadString(obj, "target") ?? string.Empty,
            Text = ReadString(obj, "text") ?? string.Empty,
            Key = ReadString(obj, "key") ?? string.Empty,
            Direction = ReadString(obj, "direction") ?? string.Empty,
            Command = ReadString(obj, "command") ?? string.Empty,
            Operation = ReadString(obj, "operation") ?? string.Empty,
            Arguments = ReadArguments(obj),
            Element = ReadInt(obj, "element"),
            X = ReadInt(obj, "x"),
            Y = ReadInt(obj, "y"),
            Reply = ReadString(obj, "reply") ?? string.Empty,
            DependsOn = deps,
            Source = "model",
            Order = index,
        };
    }

    private static readonly Regex StepsArrayRegex = new(
        "\"steps\"\\s*:\\s*\\[",
        RegexOptions.Compiled);

    /// <summary>
    /// Finds brace-balanced JSON objects inside a (possibly incomplete) "steps"
    /// array or top-level array. The boolean out flag is reserved for future
    /// shapes and is currently always false.
    /// </summary>
    private static List<string> ExtractCompletePlanObjects(string text, out bool unsupportedShape)
    {
        unsupportedShape = false;
        var objects = new List<string>();
        var trimmedStart = 0;
        while (trimmedStart < text.Length && char.IsWhiteSpace(text[trimmedStart])) trimmedStart++;

        var arrayStart = -1;
        if (trimmedStart < text.Length && text[trimmedStart] == '[')
        {
            arrayStart = trimmedStart + 1;
        }
        else
        {
            var match = StepsArrayRegex.Match(text);
            if (match.Success) arrayStart = match.Index + match.Length;
        }
        if (arrayStart < 0) return objects;

        var depth = 0;
        var objectStart = -1;
        var inString = false;
        var escape = false;
        for (var i = arrayStart; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) { escape = false; continue; }
                if (c == '\\') { escape = true; continue; }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '{')
            {
                if (depth == 0) objectStart = i;
                depth++;
            }
            else if (c == '}')
            {
                if (depth > 0)
                {
                    depth--;
                    if (depth == 0 && objectStart >= 0)
                    {
                        objects.Add(text.Substring(objectStart, i - objectStart + 1));
                        objectStart = -1;
                    }
                }
            }
            else if (c == ']' && depth == 0)
            {
                break;
            }
        }

        return objects;
    }

    /// <summary>
    /// Reads the model's JSON step (tolerating markdown fences and extra text)
    /// and falls back to the legacy REPLY:/command format if it is not JSON.
    /// </summary>
    public static AgentAction? ParseActionJson(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return null;

        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            text = string.Join("\n", text.Replace("\r\n", "\n")
                .Split('\n')
                .Where(l => !l.StartsWith("```", StringComparison.Ordinal))).Trim();
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            var json = text.Substring(start, end - start + 1);
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var action = new AgentAction
                    {
                        Transcript = ReadString(root, "transcript") ?? string.Empty,
                        Reply = ReadString(root, "reply") ?? string.Empty,
                    };

                    if (TryGetProperty(root, "action", out var act))
                    {
                        if (act.ValueKind == JsonValueKind.Object)
                        {
                            ApplyActionFields(action, act, includeType: true);
                        }
                        else if (act.ValueKind == JsonValueKind.String)
                        {
                            ApplyLegacy(action, act.GetString() ?? string.Empty);
                        }
                    }

                    // Tolerate a flat response without the nested "action" object.
                    if (action.Type.Length == 0 && TryGetProperty(root, "type", out _))
                    {
                        ApplyActionFields(action, root, includeType: true);
                    }

                    if (action.Type.Length == 0 && string.IsNullOrWhiteSpace(action.Reply))
                    {
                        return null;
                    }

                    if (action.Type.Length == 0) action.Type = "done";
                    return action;
                }
            }
            catch (JsonException)
            {
                // Not valid JSON: use the legacy parser below.
            }
        }

        var (reply, command) = Parse(text);
        var fallback = new AgentAction { Reply = reply };
        if (string.IsNullOrWhiteSpace(command) || command.Equals("DONE", StringComparison.OrdinalIgnoreCase))
        {
            fallback.Type = "done";
            return fallback;
        }

        ApplyLegacy(fallback, command);
        return fallback;
    }

    private static void ApplyLegacy(AgentAction action, string command)
    {
        var cmd = (command ?? string.Empty).Trim();
        if (cmd.Length == 0)
        {
            action.Type = "done";
            return;
        }

        if (cmd.StartsWith("CLICK ", StringComparison.OrdinalIgnoreCase) && TryParseClick(cmd, out var x, out var y))
        {
            action.Type = "click";
            action.X = x;
            action.Y = y;
        }
        else if (cmd.StartsWith("TYPE ", StringComparison.OrdinalIgnoreCase))
        {
            action.Type = "type";
            action.Text = cmd.Substring(5).Trim();
        }
        else if (cmd.StartsWith("KEY ", StringComparison.OrdinalIgnoreCase))
        {
            action.Type = "key";
            action.Key = cmd.Substring(4).Trim();
        }
        else if (cmd.StartsWith("SCROLL ", StringComparison.OrdinalIgnoreCase))
        {
            action.Type = "scroll";
            action.Direction = cmd.Substring(7).Trim();
        }
        else if (cmd.StartsWith("SAY ", StringComparison.OrdinalIgnoreCase))
        {
            action.Type = "say";
            action.Text = cmd.Substring(4).Trim();
        }
        else if (cmd.Equals("DONE", StringComparison.OrdinalIgnoreCase))
        {
            action.Type = "done";
        }
        else
        {
            action.Type = "powershell";
            action.Command = StripPowerShellPrefix(cmd);
        }
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? ReadInt(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)) return n;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static void ApplyActionFields(AgentAction action, JsonElement act, bool includeType)
    {
        if (includeType)
        {
            action.Type = (ReadString(act, "type") ?? string.Empty).Trim().ToLowerInvariant();
        }
        action.Element = ReadInt(act, "element");
        action.ElementName = ReadString(act, "elementName") ?? ReadString(act, "element_name");
        action.X = ReadInt(act, "x");
        action.Y = ReadInt(act, "y");
        action.X2 = ReadInt(act, "x2") ?? ReadInt(act, "x_2");
        action.Y2 = ReadInt(act, "y2") ?? ReadInt(act, "y_2");
        action.Points = ReadPoints(act);
        action.Text = ReadString(act, "text");
        action.Key = ReadString(act, "key");
        action.Direction = ReadString(act, "direction");
        action.Target = ReadString(act, "target");
        action.Command = ReadString(act, "command");
        action.Operation = ReadString(act, "operation");
        action.Width = ReadInt(act, "width");
        action.Height = ReadInt(act, "height");
        action.Condition = ReadString(act, "condition");
        action.TimeoutMs = ReadInt(act, "timeoutMs") ?? ReadInt(act, "timeout_ms") ?? ReadInt(act, "timeout");
        action.Arguments = ReadArguments(act);
    }

    private static string? ReadArguments(JsonElement obj)
    {
        if (!TryGetProperty(obj, "arguments", out var value) &&
            !TryGetProperty(obj, "args", out value))
        {
            return null;
        }
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        if (value.ValueKind == JsonValueKind.Object || value.ValueKind == JsonValueKind.Array)
        {
            return value.GetRawText();
        }
        return null;
    }

    private static List<AgentPoint>? ReadPoints(JsonElement obj)
    {
        if (!TryGetProperty(obj, "points", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var points = new List<AgentPoint>();
        foreach (var item in array.EnumerateArray())
        {
            if (points.Count >= 400) break;
            if (item.ValueKind == JsonValueKind.Object)
            {
                var x = ReadInt(item, "x");
                var y = ReadInt(item, "y");
                if (x is int ix && y is int iy) points.Add(new AgentPoint { X = ix, Y = iy });
            }
            else if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 2)
            {
                var x = ReadIntElement(item[0]);
                var y = ReadIntElement(item[1]);
                if (x is int ix && y is int iy) points.Add(new AgentPoint { X = ix, Y = iy });
            }
        }
        return points.Count >= 2 ? points : null;
    }

    private static int? ReadIntElement(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)) return n;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static readonly Regex PartialReplyRegex = new(
        "\"reply\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)",
        RegexOptions.Compiled);

    private static readonly Regex PartialTranscriptRegex = new(
        "\"transcript\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)",
        RegexOptions.Compiled);

    private static readonly Regex ActionKeyRegex = new(
        "\"action\"\\s*:\\s*",
        RegexOptions.Compiled);

    /// <summary>
    /// Pulls the in-progress "reply" string out of a partially streamed JSON
    /// response so the floating pill can show tokens as they arrive.
    /// </summary>
    public static string? ExtractPartialReply(string? partialJson)
    {
        if (string.IsNullOrEmpty(partialJson)) return null;
        var match = PartialReplyRegex.Match(partialJson);
        if (!match.Success) return null;
        return UnescapePartialString(match.Groups[1].Value);
    }

    /// <summary>
    /// Returns the action as soon as its JSON object is complete in a
    /// partially streamed response (with the reply/transcript seen so far),
    /// before the outer response finishes. Null while still incomplete.
    /// </summary>
    public static AgentAction? TryParseEarlyAction(string? partialJson)
    {
        if (string.IsNullOrEmpty(partialJson)) return null;
        var match = ActionKeyRegex.Match(partialJson);
        if (!match.Success) return null;
        var start = match.Index + match.Length;
        if (start >= partialJson.Length || partialJson[start] != '{') return null;

        var end = FindMatchingBrace(partialJson, start);
        if (end < 0) return null;

        try
        {
            using var doc = JsonDocument.Parse(partialJson.Substring(start, end - start + 1));
            var act = doc.RootElement;
            if (act.ValueKind != JsonValueKind.Object) return null;

            var transcriptMatch = PartialTranscriptRegex.Match(partialJson);
            var action = new AgentAction
            {
                Reply = ExtractPartialReply(partialJson) ?? string.Empty,
                Transcript = transcriptMatch.Success
                    ? UnescapePartialString(transcriptMatch.Groups[1].Value) ?? string.Empty
                    : string.Empty,
            };
            ApplyActionFields(action, act, includeType: true);
            if (action.Type.Length == 0) return null;
            return action;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? UnescapePartialString(string raw)
    {
        try
        {
            return JsonSerializer.Deserialize<string>("\"" + raw + "\"");
        }
        catch
        {
            return raw.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");
        }
    }

    private static int FindMatchingBrace(string text, int openIndex)
    {
        var depth = 0;
        var inString = false;
        var escape = false;
        for (var i = openIndex; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) { escape = false; continue; }
                if (c == '\\') { escape = true; continue; }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    /// <summary>Parses "ctrl+t", "alt+tab", "win+up", "media_play_pause", "enter", "f5", ... into a virtual key and modifiers.</summary>
    public static bool TryParseKeyCombo(string? key, out ushort vk, out bool ctrl, out bool alt, out bool shift) =>
        TryParseKeyCombo(key, out vk, out ctrl, out alt, out shift, out _);

    public static bool TryParseKeyCombo(string? key, out ushort vk, out bool ctrl, out bool alt, out bool shift, out bool win)
    {
        vk = 0;
        ctrl = alt = shift = win = false;

        var raw = (key ?? string.Empty).Trim().ToLowerInvariant();
        if (raw.Length == 0) return false;

        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i])
            {
                case "ctrl":
                case "control":
                    ctrl = true;
                    break;
                case "alt":
                    alt = true;
                    break;
                case "shift":
                    shift = true;
                    break;
                case "win":
                case "windows":
                case "super":
                case "meta":
                    win = true;
                    break;
                default:
                    return false;
            }
        }

        vk = VirtualKeyFor(parts[^1]);
        return vk != 0;
    }

    private static ushort VirtualKeyFor(string token) => token switch
    {
        "enter" or "return" => 0x0D,
        "tab" => 0x09,
        "escape" or "esc" => 0x1B,
        "space" => 0x20,
        "backspace" or "bksp" => 0x08,
        "delete" or "del" => 0x2E,
        "insert" or "ins" => 0x2D,
        "up" => 0x26,
        "down" => 0x28,
        "left" => 0x25,
        "right" => 0x27,
        "home" => 0x24,
        "end" => 0x23,
        "pageup" or "pgup" => 0x21,
        "pagedown" or "pgdn" => 0x22,
        "printscreen" or "print_screen" or "prtsc" => 0x2C,
        "capslock" or "caps_lock" => 0x14,
        "media_play_pause" or "mediaplaypause" or "playpause" or "play/pause" or "play" or "pause" => 0xB3,
        "media_next" or "medianext" or "mediatracknext" or "nexttrack" or "next_track" => 0xB0,
        "media_prev" or "media_previous" or "mediaprev" or "previous_track" or "prev_track" or "prevtrack" => 0xB1,
        "media_stop" or "mediastop" => 0xB2,
        "volume_mute" or "volumemute" or "mute" => 0xAD,
        "volume_down" or "volumedown" or "volumedown_key" => 0xAE,
        "volume_up" or "volumeup" or "volumeup_key" => 0xAF,
        "minus" or "-" => 0xBD,
        "equals" or "=" => 0xBB,
        "comma" or "," => 0xBC,
        "period" or "." => 0xBE,
        "slash" or "/" => 0xBF,
        "semicolon" or ";" => 0xBA,
        "quote" or "'" => 0xDE,
        "[" or "leftbracket" => 0xDB,
        "]" or "rightbracket" => 0xDD,
        "\\" or "backslash" => 0xDC,
        "`" or "backtick" => 0xC0,
        _ when token.Length == 1 && token[0] is >= 'a' and <= 'z' => (ushort)char.ToUpperInvariant(token[0]),
        _ when token.Length == 1 && token[0] is >= '0' and <= '9' => (ushort)token[0],
        _ when token.Length >= 2 && token[0] == 'f' &&
               int.TryParse(token.Substring(1), out var n) && n >= 1 && n <= 12 => (ushort)(0x6F + n),
        _ => 0,
    };

    /// <summary>
    /// Maps a coordinate in a downscaled screenshot back to physical screen
    /// pixels, accounting for the capture bounds and DPI scaling.
    /// </summary>
    public static int ScalePoint(int point, int imageSize, int boundsSize, int boundsOrigin)
    {
        if (imageSize <= 0) return boundsOrigin + point;
        return boundsOrigin + (int)Math.Round(point * (boundsSize / (double)imageSize));
    }

    /// <summary>Stable signature of an action for loop-stuck detection.</summary>
    public static string ActionSignature(AgentAction action)
    {
        if (action == null) return string.Empty;
        var parts = new[]
        {
            (action.Type ?? string.Empty).Trim().ToLowerInvariant(),
            action.Element?.ToString() ?? string.Empty,
            action.ElementName ?? string.Empty,
            action.X?.ToString() ?? string.Empty,
            action.Y?.ToString() ?? string.Empty,
            action.X2?.ToString() ?? string.Empty,
            action.Y2?.ToString() ?? string.Empty,
            action.Points != null
                ? string.Join(";", action.Points.Select(p => $"{p.X},{p.Y}"))
                : string.Empty,
            action.Text ?? string.Empty,
            action.Key ?? string.Empty,
            (action.Direction ?? string.Empty).Trim().ToLowerInvariant(),
            action.Target ?? string.Empty,
            action.Command ?? string.Empty,
            (action.Operation ?? string.Empty).Trim().ToLowerInvariant(),
            action.Width?.ToString() ?? string.Empty,
            action.Height?.ToString() ?? string.Empty,
            action.Condition ?? string.Empty,
            action.TimeoutMs?.ToString() ?? string.Empty,
            action.Arguments ?? string.Empty,
        };
        return string.Join("|", parts);
    }
}


/// <summary>How consequential an action is, for the approval gate.</summary>
public enum ActionRisk
{
    Safe,
    Changing,
    Risky,
    Blocked,
}

/// <summary>
/// Single pure rule for when an action needs the user's permission. Shared by
/// local actions, personal commands and the vision loop so the approval mode
/// chip means the same thing everywhere.
/// </summary>
public static class ActionPolicy
{
    public static string NormalizeMode(string? approvalMode)
    {
        var mode = (approvalMode ?? "smart").Trim().ToLowerInvariant();
        return mode is "every" or "never" ? mode : "smart";
    }

    public static bool NeedsConfirmation(string? approvalMode, ActionRisk risk, bool explicitlyConfirmed = false)
    {
        var mode = NormalizeMode(approvalMode);
        if (risk is ActionRisk.Blocked or ActionRisk.Risky) return true;
        if (risk == ActionRisk.Safe) return false;
        return mode == "every" || (explicitlyConfirmed && mode != "never");
    }

    public static ActionRisk ShellRisk(string? command, bool explicitlyConfirmed = false)
    {
        _ = explicitlyConfirmed;
        return ShellPolicy.Classify(command).Risk;
    }

    public static bool NeedsShellConfirmation(string? command, string? approvalMode, bool explicitlyConfirmed = false)
        => NeedsConfirmation(approvalMode, ShellRisk(command, explicitlyConfirmed), explicitlyConfirmed);
}
