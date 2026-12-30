using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 2d: the command phrases handed to Block 4 as hotwords for the current mode. Multi-word runs
/// only while dictating, so prose is not pulled towards "click" or "undo".
/// </summary>
public class CommandPhrasesTests
{
    private static IReadOnlyList<string> For(Mode mode) => CommandPhrases.Hotwords(Run.Data.Commands, mode);

    // 15 Dec 2026 live run: Notepad's tab "Mm-hmm.. Modified." (its first line) was a hotword, and
    // every unclear sound after it came out "Mm-hmm." Names that read like text are not names.
    [Theory]
    [InlineData("Mm-hmm.. Modified.", true)]
    [InlineData("*Mm-hmm. - Notepad", true)]
    [InlineData("Thanks for your time.", true)]
    [InlineData("Can we start now?", true)]
    [InlineData("Agenda. Modified.", true)]
    [InlineData("Send", false)]
    [InlineData("Save As...", false)]
    [InlineData("notes.txt", false)]
    [InlineData("Version 2.5", false)]
    [InlineData("Untitled", false)]
    [InlineData("Type a message", false)]
    public void Names_that_read_like_text_are_not_hotwords(string name, bool text) =>
        Assert.Equal(text, CommandPhrases.ReadsLikeText(name));

    [Fact]
    public void Command_mode_has_whole_phrases_and_literal_runs()
    {
        var phrases = For(Mode.Command);

        Assert.Contains("new line", phrases);
        Assert.Contains("switch to", phrases);   // from "switch to <app>"
        Assert.Contains("undo", phrases);        // a whole one-word command
        Assert.Contains("command mode", phrases);
        Assert.DoesNotContain("press", phrases); // one word cut from "press <control>"
        Assert.Contains("click", phrases);       // the short form "click", a whole one-word command
        Assert.Equal(phrases.Count, phrases.Distinct().Count());
    }

    [Fact]
    public void Dictation_mode_has_only_multi_word_phrases()
    {
        var phrases = For(Mode.Dictation);

        Assert.NotEmpty(phrases);
        Assert.All(phrases, p => Assert.Contains(' ', p));
        Assert.Contains("new line", phrases);
        Assert.DoesNotContain("undo", phrases);
    }

    [Fact]
    public void What_the_recogniser_hears_wrongly_is_no_hint_for_it()
    {
        var phrases = For(Mode.Command);

        Assert.Contains("show numbers", phrases);
        Assert.DoesNotContain(phrases, p => p is "two numbers" or "numbers" or "to numbers" or "close everything");
    }

    [Fact]
    public void Asleep_only_the_wake_phrases()
    {
        var phrases = For(Mode.Sleep);

        Assert.Contains("wake up", phrases);
        Assert.Contains("start listening", phrases);
        Assert.DoesNotContain("new line", phrases);
    }

    [Fact]
    public void Lowercase_with_no_digits_or_slots()
    {
        foreach (var mode in new[] { Mode.Command, Mode.Dictation, Mode.Spelling, Mode.Sleep })
        {
            Assert.All(For(mode), p =>
            {
                if (!CommandPhrases.AlsoSaid.Contains(p)) Assert.Equal(p.ToLowerInvariant(), p); // names there are written as the recogniser writes them
                Assert.DoesNotContain('<', p);
                Assert.False(p.Split(' ').Any(w => w.All(char.IsAsciiDigit)), p);
            });
        }
    }
}
