using Assistant.Understand.Config;

namespace Assistant.Understand.Tests;

/// <summary>understand.yaml dictation: (20 Dec 2026).</summary>
public class DictationConfigTests
{
    private static DictationConfig Parse(string section)
    {
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml")).Replace("\r\n", "\n");
        return ConfigLoader.Parse(yaml[..(yaml.IndexOf("\ndictation:\n", StringComparison.Ordinal) + 1)] + section).Dictation;
    }

    [Fact]
    public void The_shipped_section_says_what_the_defaults_are()
    {
        var shipped = UnderstandData.Load().Config.Dictation;
        var defaults = Parse("");
        foreach (var property in typeof(DictationConfig).GetProperties())
        {
            var (a, b) = (property.GetValue(shipped), property.GetValue(defaults));
            if (a is IEnumerable<string> set && a is not string) Assert.Equal(((IEnumerable<string>)b!).Order(), set.Order());
            else Assert.Equal(b, a);
        }
    }

    [Fact]
    public void Settings_are_read()
    {
        var d = Parse("dictation:\n  quiet_audio: off\n  paste_never_in: [Slack.exe]\n  type_last_key: \"\"\n  release_pad_ms: 150\n");
        Assert.Equal(QuietAudio.Off, d.QuietAudio);
        Assert.Contains("slack", d.PasteNeverIn);
        Assert.Equal("", d.TypeLastKey);
        Assert.Equal(150, d.ReleasePadMs);
        Assert.True(d.Paste); // not mentioned: its default
    }

    [Theory]
    [InlineData("release_pad_ms: 10")]
    [InlineData("quiet_audio: loud")]
    [InlineData("duck_to: 2")]
    [InlineData("history: -1")]
    [InlineData("no_such_setting: true")]
    public void A_wrong_setting_is_refused(string line) => Assert.ThrowsAny<Exception>(() => Parse($"dictation:\n  {line}\n"));
}
