using System.Globalization;
using System.Text;
using VoicePc.Routing;

namespace VoicePc.Feedback;

/// <summary>
/// The status bar's wording for a routing decision: "Open Google Chrome", "Scroll down × 3", "New
/// line", "Type “review the budget”". Built from the command's id and slot values rather than from the
/// recogniser's casing and punctuation, so "open chrome," and "Open Chrome." read the same. Commands
/// without a title here fall back to the words as spoken. Titles are keyed by commands.yaml ids
/// (VoicePc.Routing.Grammar.CommandsYaml).
/// </summary>
public static class CommandText
{
    /// <summary>
    /// Titles by command id. <c>{slot}</c> is the slot's value, <c>{a,b}</c> the first slot present,
    /// <c>{slot|text}</c> the slot or else the text; <c>[ … ]</c> is kept only when every slot in it
    /// has a value. Null means "use the words as spoken" (the template's wording carries the meaning).
    /// </summary>
    private static readonly Dictionary<string, string?> Titles = new(StringComparer.Ordinal)
    {
        // Ids are commands.yaml's (CommandsYaml). An id missing here reads as spoken.
        // Apps and windows
        ["open_app"] = "Open {app}",
        ["switch_app"] = "Switch to {app}",
        ["close_window"] = "Close the window",
        ["minimize_window"] = "Minimise the window",
        ["maximize_window"] = "Maximise the window",
        ["restore_window"] = "Restore the window",
        ["go_back"] = "Go back",
        ["back_short"] = "Go back",
        ["forward_short"] = "Go forward",
        // On the screen
        ["click_control"] = "Click {element}",
        ["check_control"] = "Toggle {element}",
        ["expand_control"] = "Expand {element}",
        ["collapse_control"] = "Collapse {element}",
        ["focus_control"] = "Go to {element}",
        ["click_short"] = "Click here",
        ["click_number"] = "Click number {number}",
        ["number_short"] = "Choose number {number}",
        ["show_numbers"] = "Show numbers",
        ["hide_numbers"] = "Hide numbers",
        ["scroll_up"] = "Scroll up[ × {number}]",
        ["scroll_down"] = "Scroll down[ × {number}]",
        ["next_field"] = "Next field",
        ["previous_field"] = "Previous field",
        ["press_keys"] = "Press {keys}",
        // Editing
        ["select_that"] = "Select that",
        ["select_all"] = "Select all",
        ["delete_that"] = "Delete that",
        ["cut"] = "Cut",
        ["copy"] = "Copy",
        ["paste"] = "Paste",
        ["undo"] = "Undo",
        ["redo"] = "Redo",
        ["type_that"] = "Type that",
        ["make_that_a_command"] = "Make that a command",
        ["scratch_that"] = "Scratch that",
        ["restore_that"] = "Put that back",
        ["show_changes"] = "Show changes",
        // System
        ["louder_short"] = "Volume up",
        ["quieter_short"] = "Volume down",
        ["captions_on"] = "Captions on",
        ["captions_off"] = "Captions off",
        ["clean_mode"] = "Clean dictation",
        ["verbatim_mode"] = "Verbatim dictation",
        [CommandIds.WhatCanISay] = "Show what you can say",

        // Dictation commands (Layer 8)
        ["new_line"] = "New line",
        ["new_paragraph"] = "New paragraph",
        ["list_start_bullet"] = "Start a bulleted list",
        ["list_start_numbered"] = "Start a numbered list",
        ["list_next"] = "Next item",
        ["list_indent"] = "Indent",
        ["list_outdent"] = "Outdent",
        ["list_end"] = "Exit the list",
        ["format_bold_that"] = "Bold that",
        ["format_italic_that"] = "Italicise that",
        ["format_underline_that"] = "Underline that",
        ["format_bold_on"] = "Bold on",
        ["format_bold_off"] = "Bold off",
        ["format_italic_on"] = "Italics on",
        ["format_italic_off"] = "Italics off",
        ["format_underline_on"] = "Underline on",
        ["format_underline_off"] = "Underline off",
        ["format_heading_1"] = "Heading 1",
        ["format_heading_2"] = "Heading 2",
        ["format_heading_3"] = "Heading 3",
        ["format_normal"] = "Normal text",
    };

    /// <summary>The title of a routing decision.</summary>
    /// <param name="appName">Display name for a normalised {app} value ("google chrome" → "Google Chrome"), when known.</param>
    public static string Title(RouteEvent route, Func<string, string?>? appName = null) => route switch
    {
        CommandRoute { Match: { } m } c => Title(m, c.Text, appName),
        CommandRoute c => Spoken(c.Text),
        DictationCommandRoute d => Title(d.Match, d.Text, appName),
        DictationTextRoute t => $"Type “{Shorten(t.Text.Trim(), 48)}”",
        ControlRoute ctl => Title(ctl.Action),
        SpellingRoute s => s.Action switch
        {
            SpellingAction.Characters => $"Spell “{s.Characters}”",
            SpellingAction.Backspace => "Backspace",
            SpellingAction.Done => "Done spelling",
            _ => "Cancel spelling",
        },
        _ => Spoken(route.Text),
    };

    /// <summary>The title of a matched command; <paramref name="spoken"/> is used when the id has none.</summary>
    public static string Title(CommandMatch match, string spoken, Func<string, string?>? appName = null)
    {
        if (Titles.TryGetValue(match.Id, out var pattern) && pattern is not null && Fill(pattern, match, appName) is { Length: > 0 } title)
        {
            return title;
        }
        return Spoken(spoken);
    }

    /// <summary>What a control phrase does, in words.</summary>
    public static string Title(ControlAction action) => action switch
    {
        ControlAction.StartListening => "Start listening",
        ControlAction.StopListening => "Stop listening",
        ControlAction.Sleep => "Go to sleep",
        ControlAction.Wake => "Wake up",
        ControlAction.CommandMode => "Command mode",
        ControlAction.DictationMode => "Dictation mode",
        ControlAction.SpellingMode => "Spelling mode",
        ControlAction.AutoMode => "Default mode",
        _ => "Stop",
    };

    /// <summary>The mode's name as the bar shows it.</summary>
    public static string ModeName(RecognitionMode mode) => mode switch
    {
        RecognitionMode.Command => "Command",
        RecognitionMode.Dictation => "Dictation",
        RecognitionMode.Spelling => "Spelling",
        _ => "Sleeping",
    };

    /// <summary>Recognised words as a title: trimmed, without the closing punctuation, first letter capitalised.</summary>
    public static string Spoken(string text)
    {
        string t = text.Trim().TrimStart(',', '.', ';', ':', '-', ' ').TrimEnd('.', ',', ';', ':', '!', '?', ' ');
        return t.Length == 0 ? t : char.ToUpper(t[0], CultureInfo.InvariantCulture) + t[1..];
    }

    /// <summary>Shortens long text at a word boundary, with an ellipsis.</summary>
    public static string Shorten(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }
        int cut = text.LastIndexOf(' ', Math.Max(0, max - 1));
        if (cut < max / 2)
        {
            cut = max - 1;
        }
        return text[..cut].TrimEnd(',', ' ') + "…";
    }

    private static string? Fill(string pattern, CommandMatch match, Func<string, string?>? appName)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '[')
            {
                int close = pattern.IndexOf(']', i);
                if (Fill(pattern[(i + 1)..close], match, appName) is { } inner)
                {
                    sb.Append(inner);
                }
                i = close + 1;
            }
            else if (c == '{')
            {
                int close = pattern.IndexOf('}', i);
                string spec = pattern[(i + 1)..close];
                string? fallback = null;
                int bar = spec.IndexOf('|');
                if (bar >= 0)
                {
                    fallback = spec[(bar + 1)..];
                    spec = spec[..bar];
                }
                string? value = null;
                foreach (string name in spec.Split(','))
                {
                    if (match.Slot(name) is { Length: > 0 } v)
                    {
                        value = Format(name, v, appName);
                        break;
                    }
                }
                value ??= fallback;
                if (value is null)
                {
                    return null;
                }
                sb.Append(value);
                i = close + 1;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        return sb.ToString();
    }

    private static string Format(string slot, string value, Func<string, string?>? appName) => slot switch
    {
        "app" => appName?.Invoke(value) ?? TitleCase(value),
        "element" or "words" or "text" or "query" => $"“{value}”",
        "keys" or "setting" => TitleCase(value),
        _ => value,
    };

    private static string TitleCase(string value) =>
        string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]));
}
