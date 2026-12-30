using System.Text.RegularExpressions;
using Assistant.Contracts;
using Assistant.Understand.Assist;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>
/// 29 Dec 2026: fields that take a few words and no sentence: an address, what to look for, a name. "Type youtube" was
/// written as "Youtube." into the address bar, and "type my report" as "My report." where a file got its name.
/// </summary>
/// <param name="Capital">False: nor does what is typed begin with a capital of our own ("youtube.com", "asha@example.com").</param>
public sealed record ShortField(bool Capital)
{
    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Looks = R(@"\b(?:address|url|web ?site|search|find|filter|go to|jump to|look up|omnibox|what are you looking for|type a command|e-?mail(?: address)?|user ?name|user id|password|passcode|otp|pin|link)\b");
    private static readonly Regex Names = R(@"\b(?:file ?name|folder ?name|first name|last name|full name|surname|name|subject|title|label|tags?|keywords?|city|town|state|country|zip|post ?code|pin ?code|phone|mobile|number|amount|quantity|price|date|time|age|company|location|recipients?)\b|^(?:to|cc|bcc|rename)\b");

    /// <summary>What wants whole sentences though its name has such a word in it: "Email body", "Address your feedback here", "Write a message to Asha".</summary>
    private static readonly Regex Writes = R(@"\b(?:message|body|comment|comments|description|note|notes|reply|text editor|content|feedback|review|post|bio|about|write|answer|question|explain|describe|page \d+)\b");

    /// <summary>Null: a field that takes sentences, as far as its name tells.</summary>
    public static ShortField? Of(FocusedField? field) =>
        field is not { ControlType: "Edit" or "ComboBox", Kind: not (FieldKind.Terminal or FieldKind.Code) } || string.IsNullOrWhiteSpace(field.Name) || field.Name.Length > 80 || Writes.IsMatch(field.Name) ? null
        : Looks.IsMatch(field.Name) ? new ShortField(Capital: false) : Names.IsMatch(field.Name) ? new ShortField(Capital: true) : null;

    private static readonly Regex At = R(@"^(?<who>[\w.+-]+(?: [\w.+-]+){0,2}) at (?<host>[\w-]+(?:\.[\w-]+)+)$");

    /// <summary>The text without the full stop at its end, and without a capital that is not the word's own; "bbc dot com" and "asha at example dot com" as they are written.</summary>
    public string Fit(string text)
    {
        if (text.EndsWith('.') && !text.EndsWith("..", StringComparison.Ordinal)) text = text[..^1];
        if (Capital) return text;
        text = WebWords.Spelled(DictationMode.Uncapitalise(text));
        return At.Match(text) is { Success: true } mail ? $"{mail.Groups["who"].Value.Replace(" ", "", StringComparison.Ordinal)}@{mail.Groups["host"].Value}" : text;
    }
}
