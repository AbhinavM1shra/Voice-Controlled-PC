using Assistant.Understand.Config;

namespace Assistant.Understand.Tests;

/// <summary>Feedback experiment 1 (15 Dec 2026): understand.yaml feedback: and the mark hotkey.</summary>
public class FeedbackConfigTests
{
    private static string Yaml => File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));

    [Fact]
    public void The_settings_come_from_understand_yaml()
    {
        var feedback = UnderstandData.Load().Config.Feedback;

        Assert.Equal(0.30, feedback.RedBelow);
        Assert.Equal(0.60, feedback.YellowBelow);
        Assert.Equal(5, feedback.RecentUtterances);
        Assert.Equal("Ctrl+Alt+W", feedback.MarkHotkey.ToString());
    }

    [Fact]
    public void Without_the_section_the_defaults_hold() =>
        Assert.Equal(new FeedbackConfig(), ConfigLoader.Parse(Without("feedback:")).Feedback);

    /// <summary>understand.yaml without one of its sections.</summary>
    private static string Without(string section)
    {
        var lines = Yaml.Split('\n').ToList();
        var start = lines.FindIndex(l => l.TrimEnd() == section);
        Assert.True(start >= 0);
        var end = start + 1;
        while (end < lines.Count && (lines[end].StartsWith(' ') || lines[end].Trim().Length == 0)) end++;
        lines.RemoveRange(start, end - start);
        return string.Join('\n', lines);
    }

    /// <summary>Round 3, step 3: the names for --extra-hotwords; none without the section.</summary>
    [Fact]
    public void The_extra_hotwords_come_from_understand_yaml()
    {
        Assert.Equal(["Rahul", "Priya", "Neha", "Karthik", "Ananya", "Lakshmi", "Arjun", "Sandeep Chaudhary", "Bengaluru",
            "Hyderabad", "Pune", "Diwali", "lakh", "crore", "ThinkPad", "Yoga Slim"], UnderstandData.Load().Config.ExtraHotwords);
        Assert.Empty(ConfigLoader.Parse(Without("hotwords:")).ExtraHotwords);
    }

    [Theory]
    [InlineData("red_below: 0.30", "red_below: 0.70", "red_below must not be above")]
    [InlineData("red_below: 0.30", "red_below: 1.5", "feedback.red_below must be a number from 0 to 1")]
    [InlineData("recent_utterances: 5", "recent_utterances: 0", "feedback.recent_utterances must be 1 to 20")]
    [InlineData("mark_hotkey: Ctrl+Alt+W", "mark_hotkey: Shift+M", "feedback.mark_hotkey")]
    [InlineData("mark_hotkey: Ctrl+Alt+W", "mark_hotkey: Ctrl+Alt+Enter", "feedback.mark_hotkey")]
    public void Bad_settings_are_errors(string from, string to, string message)
    {
        Assert.Contains(from, Yaml);
        var e = Assert.Throws<InvalidDataException>(() => ConfigLoader.Parse(Yaml.Replace(from, to)));
        Assert.Contains(message, e.Message);
    }

    [Theory]
    [InlineData("Ctrl+Alt+W", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, "W", "Ctrl+Alt+W")]
    [InlineData("ctrl + alt + w", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, "W", "Ctrl+Alt+W")]
    [InlineData("Ctrl+Alt+Shift+M", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt | HotkeyModifiers.Shift, "M", "Ctrl+Alt+Shift+M")]
    [InlineData("Alt+Ctrl+F12", HotkeyModifiers.Ctrl | HotkeyModifiers.Alt, "F12", "Ctrl+Alt+F12")]
    [InlineData("Win+Alt+1", HotkeyModifiers.Alt | HotkeyModifiers.Win, "1", "Alt+Win+1")]
    [InlineData("Control+Q", HotkeyModifiers.Ctrl, "Q", "Ctrl+Q")]
    public void Hotkeys_parse(string text, HotkeyModifiers modifiers, string key, string written)
    {
        var hotkey = Hotkey.Parse(text);

        Assert.Equal(modifiers, hotkey.Modifiers);
        Assert.Equal(key, hotkey.Key);
        Assert.Equal(written, hotkey.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("W")]                 // no modifier
    [InlineData("Shift+M")]           // takes a capital away from typing
    [InlineData("Ctrl+Ctrl+W")]       // twice
    [InlineData("Ctrl+Hyper+W")]      // not a modifier
    [InlineData("Ctrl+Alt+Enter")]    // not a letter, digit or F-key
    [InlineData("Ctrl+Alt+F25")]
    [InlineData("Ctrl++W")]
    public void Bad_hotkeys_are_refused(string text) =>
        Assert.Throws<FormatException>(() => Hotkey.Parse(text));
}
