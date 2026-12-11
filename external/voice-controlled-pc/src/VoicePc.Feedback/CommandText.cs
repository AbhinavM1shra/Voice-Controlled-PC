using System.Globalization;
using System.Text;
using VoicePc.Routing;

namespace VoicePc.Feedback;

/// <summary>
/// The status bar's wording for a routing decision: "Open Google Chrome", "Scroll down × 3", "New
/// line", "Type “review the budget”". Built from the command's id and slot values rather than from the
/// recogniser's casing and punctuation, so "open chrome," and "Open Chrome." read the same. Commands
/// without a title here fall back to the words as spoken. Layer 5a's YAML registry will carry a title
/// per entry (its "description" field); this table covers the built-in phrases until then.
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
        // Commands (Layer 5a's first command set)
        ["app.open"] = "Open {app}",
        ["app.close"] = "Close {app}",
        ["app.switch"] = "Switch to {app}",
        ["window.minimize"] = "Minimise {app|the window}",
        ["window.maximize"] = "Maximise {app|the window}",
        ["window.restore"] = "Restore {app|the window}",
        ["window.close"] = "Close the window",
        ["window.snap"] = "Snap {app|the window} {direction}",
        ["desktop.show"] = "Show the desktop",
        ["task.switcher"] = "Show the task switcher",
        ["element.click"] = "Click {element}",
        ["element.click_number"] = "Click number {number}",
        ["element.number"] = "Choose number {number}",
        ["element.double_click"] = "Double-click {element,number|here}",
        ["element.right_click"] = "Right-click {element,number|here}",
        ["element.click_here"] = "Click here",
        ["overlay.numbers_show"] = "Show numbers",
        ["overlay.numbers_hide"] = "Hide numbers",
        ["overlay.grid_show"] = "Show the grid",
        ["overlay.grid_hide"] = "Hide the grid",
        ["scroll"] = "Scroll {direction}[ × {count}]",
        ["scroll.edge"] = null,
        ["nav.back"] = "Go back",
        ["nav.back_short"] = "Go back",
        ["nav.forward"] = "Go forward",
        ["nav.forward_short"] = "Go forward",
        ["keys.press"] = "Press {keys}",
        ["edit.select_all"] = "Select all",
        ["edit.copy"] = "Copy",
        ["edit.cut"] = "Cut",
        ["edit.paste"] = "Paste",
        ["edit.undo"] = "Undo",
        ["edit.redo"] = "Redo",
        ["edit.save"] = "Save",
        ["search.web"] = "Search[ {app}] for {query}",
        ["volume.up"] = "Volume up",
        ["volume.up_short"] = "Volume up",
        ["volume.down"] = "Volume down",
        ["volume.down_short"] = "Volume down",
        ["volume.mute"] = null,
        ["volume.set"] = "Set the volume to {number}%",
        ["dark_mode.on"] = "Turn on dark mode",
        ["dark_mode.off"] = "Turn off dark mode",
        ["settings.open"] = "Open[ {setting}] settings",
        ["help.what_can_i_say"] = "Show what you can say",

        // Dictation commands (Layer 8)
        ["dictation.new_line"] = "New line",
        ["dictation.new_paragraph"] = "New paragraph",
        ["dictation.heading"] = "Heading {number}[: {text}]",
        ["dictation.list_bulleted"] = "Start a bulleted list",
        ["dictation.list_numbered"] = "Start a numbered list",
        ["dictation.list_next"] = "Next item",
        ["dictation.list_exit"] = "Exit the list",
        ["dictation.bold_that"] = "Bold that",
        ["dictation.italic_that"] = "Italicise that",
        ["dictation.underline_that"] = "Underline that",
        ["dictation.style_on"] = null,
        ["dictation.style_off"] = null,
        ["dictation.style_words"] = null,
        ["dictation.scratch"] = "Scratch that",
        ["dictation.delete_last"] = null,
        ["dictation.select"] = null,
        ["dictation.correct"] = null,
        ["dictation.pick"] = "Pick {number}",
        ["dictation.cap"] = null,
        ["dictation.clean_up_undo"] = "Undo clean-up",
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
