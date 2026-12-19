using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>formatting.yaml modes (how dictation is written per app and site) and "stop dictation" (20 Dec 2026).</summary>
public sealed class DictationModeTests
{
    private static readonly IReadOnlyList<DictationMode> Shipped = FormattingRules.Load(UnderstandData.DefaultDirectory).Modes;

    private static async Task<string?> Dictate(string process, string words, string? site = null, UnderstandData? data = null, FieldKind kind = FieldKind.RichText)
    {
        var run = data is null ? new Run() : new Run(data: data);
        run.Pipeline.Site = _ => site;
        var screen = run.Screen.Current with
        {
            FocusedApp = new FocusedApp(process, process, "window"),
            FocusedField = new FocusedField("Field", "Edit", kind, false),
        };
        var speech = new FakeSpeechSource(new ScriptedClock(20_000)).Parse(words);
        return (await run.Pipeline.ProcessAllAsync(speech, screen))[^1].intent?.Args["text"]?.GetValue<string>();
    }

    [Theory]
    [InlineData("WindowsTerminal.exe", "terminal")]
    [InlineData("code.exe", "code")]
    [InlineData("slack.exe", "chat")]
    [InlineData("notepad.exe", null)]
    public void The_app_picks_the_mode(string process, string? mode)
    {
        var screen = new Run().Screen.Current with { FocusedApp = new FocusedApp(process, process, "") };
        Assert.Equal(mode, DictationMode.For(Shipped, screen, null)?.Name);
    }

    [Theory]
    [InlineData("chrome.exe", "mail.google.com", "email")]
    [InlineData("firefox.exe", "web.whatsapp.com", "chat")]
    [InlineData("chrome.exe", "notmail.google.com.example.org", null)]
    [InlineData("chrome.exe", null, null)]
    [InlineData("notepad.exe", "mail.google.com", null)] // not a browser: not asked
    public void A_site_picks_the_mode_in_a_browser(string process, string? site, string? mode)
    {
        var screen = new Run().Screen.Current with { FocusedApp = new FocusedApp(process, process, "") };
        Assert.Equal(mode, DictationMode.For(Shipped, screen, _ => site)?.Name);
    }

    [Theory]
    [InlineData("https://mail.google.com/mail/u/0/#inbox", "mail.google.com")]
    [InlineData("mail.google.com/mail", "mail.google.com")]
    [InlineData("chrome://settings", null)]
    [InlineData("file:///C:/a.html", null)]
    [InlineData("", null)]
    public void Hosts(string address, string? host) => Assert.Equal(host, DictationMode.HostOf(address));

    [Theory]
    [InlineData("Git status", "git status")]
    [InlineData("API keys", "API keys")]
    [InlineData("I think", "I think")]
    [InlineData("I'm here", "I'm here")]
    [InlineData("iPhone", "iPhone")]
    public void Only_a_sentence_capital_goes(string said, string written) => Assert.Equal(written, DictationMode.Uncapitalise(said));

    [Fact]
    public async Task A_terminal_gets_no_full_stop_and_no_capital()
    {
        Assert.Equal("git status", await Dictate("WindowsTerminal.exe", "Git status. | 0.95", kind: FieldKind.Terminal));
    }

    [Fact]
    public async Task Other_apps_are_as_before()
    {
        Assert.Equal("Thanks for the update.", await Dictate("notepad.exe", "thanks for the update | 0.95"));
        Assert.Equal("Thanks for the update.", await Dictate("slack.exe", "thanks for the update | 0.95"));
        Assert.Equal("Thanks for the update.", await Dictate("chrome.exe", "thanks for the update | 0.95", "mail.google.com"));
    }

    [Fact]
    public async Task A_mode_can_write_word_for_word()
    {
        var notes = new DictationMode("notes", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "notepad" }, [], DictationStyle.Verbatim, true, true);
        var data = Run.Data with { Formatting = Run.Data.Formatting with { Modes = [notes] } };
        Assert.Equal("um thanks for the the update", await Dictate("notepad.exe", "um thanks for the the update | 0.95", data: data));
    }

    // ---- "stop dictation" ----

    private static SpeechResult Speech(params (string W, int? Start, int? End)[] words) =>
        new FakeSpeechSource(new ScriptedClock(0)).Parse("x | 0.9") with
        {
            Words = [.. words.Select(w => new WordInfo(w.W, w.Start, w.End, 0.9))],
            Text = string.Join(' ', words.Select(w => w.W)),
        };

    private static readonly IReadOnlyList<string> Phrases = new DictationConfig().StopPhrases;

    [Fact]
    public void Alone_it_leaves_nothing() =>
        Assert.Empty(StopPhrase.Strip(Speech(("Stop", 0, 200), ("dictation.", 200, 700)), Phrases)!.Words);

    [Fact]
    public void After_a_sentence_or_a_pause_only_the_text_is_left()
    {
        Assert.Equal("See you soon.", StopPhrase.Strip(Speech(("See", null, null), ("you", null, null), ("soon.", null, null), ("Stop", null, null), ("dictation.", null, null)), Phrases)!.Text);
        Assert.Equal("see you", StopPhrase.Strip(Speech(("see", 0, 200), ("you", 200, 400), ("stop", 900, 1100), ("dictation", 1100, 1600)), Phrases)!.Text);
    }

    [Fact]
    public void Inside_a_sentence_it_is_text()
    {
        Assert.Null(StopPhrase.Strip(Speech(("to", 0, 200), ("stop", 220, 400), ("dictation", 400, 900)), Phrases));
        Assert.Null(StopPhrase.Strip(Speech(("stop", 0, 200), ("dictation", 200, 400), ("now", 400, 900)), Phrases));
        Assert.Null(StopPhrase.Strip(Speech(("stop", 0, 200), ("dictation", 200, 400)), []));
    }
}
