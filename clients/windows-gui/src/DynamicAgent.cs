using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Freefall.Windows;

/// <summary>One structured step returned by the vision model.</summary>
public sealed class AgentAction
{
    public string Transcript { get; set; } = "";
    public string Reply { get; set; } = "";
    public string Type { get; set; } = "";
    public int? X { get; set; }
    public int? Y { get; set; }
    public int? Element { get; set; }
    public string? ElementName { get; set; }
    public string? Text { get; set; }
    public string? Key { get; set; }
    public string? Direction { get; set; }
    public string? Target { get; set; }
    public string? Command { get; set; }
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
                        @enum = new[] { "click", "type", "key", "scroll", "say", "done", "powershell", "open", "focus" },
                    },
                    element = new
                    {
                        type = "INTEGER",
                        description = "Id of the clickable UI element to click from the provided element list.",
                    },
                    elementName = new
                    {
                        type = "STRING",
                        description = "Visible name of the element to click when no element id matches.",
                    },
                    x = new
                    {
                        type = "INTEGER",
                        description = "X coordinate in screenshot image pixels, used only when no element matches.",
                    },
                    y = new
                    {
                        type = "INTEGER",
                        description = "Y coordinate in screenshot image pixels, used only when no element matches.",
                    },
                    text = new
                    {
                        type = "STRING",
                        description = "Text to type for 'type', or the answer for 'say'.",
                    },
                    key = new
                    {
                        type = "STRING",
                        description = "Key or combo for 'key': enter, tab, escape, ctrl+t, ctrl+w, alt+tab, ...",
                    },
                    direction = new
                    {
                        type = "STRING",
                        description = "up or down for 'scroll'.",
                    },
                    target = new
                    {
                        type = "STRING",
                        description = "App name or URL for 'open', window title for 'focus'.",
                    },
                    command = new
                    {
                        type = "STRING",
                        description = "Single PowerShell command when type is 'powershell'.",
                    },
                },
                required = new[] { "type" },
            },
        },
        required = new[] { "reply", "transcript", "action" },
    };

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
                            action.Type = (ReadString(act, "type") ?? string.Empty).Trim().ToLowerInvariant();
                            action.Element = ReadInt(act, "element");
                            action.ElementName = ReadString(act, "elementName") ?? ReadString(act, "element_name");
                            action.X = ReadInt(act, "x");
                            action.Y = ReadInt(act, "y");
                            action.Text = ReadString(act, "text");
                            action.Key = ReadString(act, "key");
                            action.Direction = ReadString(act, "direction");
                            action.Target = ReadString(act, "target");
                            action.Command = ReadString(act, "command");
                        }
                        else if (act.ValueKind == JsonValueKind.String)
                        {
                            ApplyLegacy(action, act.GetString() ?? string.Empty);
                        }
                    }

                    // Tolerate a flat response without the nested "action" object.
                    if (action.Type.Length == 0 && TryGetProperty(root, "type", out _))
                    {
                        action.Type = (ReadString(root, "type") ?? string.Empty).Trim().ToLowerInvariant();
                        action.Element = ReadInt(root, "element");
                        action.X = ReadInt(root, "x");
                        action.Y = ReadInt(root, "y");
                        action.Text = ReadString(root, "text");
                        action.Key = ReadString(root, "key");
                        action.Direction = ReadString(root, "direction");
                        action.Target = ReadString(root, "target");
                        action.Command = ReadString(root, "command");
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

    private static readonly Regex PartialReplyRegex = new(
        "\"reply\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)",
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

        var raw = match.Groups[1].Value;
        try
        {
            return JsonSerializer.Deserialize<string>("\"" + raw + "\"");
        }
        catch
        {
            return raw.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");
        }
    }

    /// <summary>Parses "ctrl+t", "alt+tab", "enter", "f5", ... into a virtual key and modifiers.</summary>
    public static bool TryParseKeyCombo(string? key, out ushort vk, out bool ctrl, out bool alt, out bool shift)
    {
        vk = 0;
        ctrl = alt = shift = false;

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
            action.Text ?? string.Empty,
            action.Key ?? string.Empty,
            (action.Direction ?? string.Empty).Trim().ToLowerInvariant(),
            action.Target ?? string.Empty,
            action.Command ?? string.Empty,
        };
        return string.Join("|", parts);
    }
}
