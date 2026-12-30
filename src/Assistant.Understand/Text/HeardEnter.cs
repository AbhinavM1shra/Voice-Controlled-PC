using Assistant.Contracts;

namespace Assistant.Understand.Text;

/// <summary>
/// 29 Dec 2026: "type weather in mumbai and press enter" was heard as "type weather in Mumbai in press centre", and all of it was
/// typed. At the end of a command "press centre" is "press enter", and a small word before it is "and".
/// </summary>
public static class HeardEnter
{
    public static SpeechResult Right(SpeechResult speech, ScreenSnapshot screen)
    {
        var words = speech.Words;
        if (words.Count < 2) return speech;
        var last = TextNorm.Simplify(words[^1].W);
        if (last is not ("enter" or "center" or "centre") || TextNorm.Simplify(words[^2].W) is not ("press" or "hit")) return speech;
        var connected = words.Count > 3 && TextNorm.Simplify(words[^3].W) is "in" or "an" or "end";
        if (last == "enter" && !connected || last != "enter" && screen.Controls.Any(c => TextNorm.Simplify(c.Name) == last)) return speech;
        var right = words.ToList();
        right[^1] = right[^1] with { W = "enter" };
        if (connected) right[^3] = right[^3] with { W = "and" };
        return speech with { Words = right, Text = string.Join(' ', right.Select(w => w.W)) };
    }
}
