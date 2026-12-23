using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Understand.Files;

namespace Assistant.Voice.Tests;

/// <summary>Stage 4, step 6: the user's short names for apps. The apps are made up, the commands are the real ones.</summary>
public sealed class AppShortNameTests : IDisposable
{
    internal static readonly AppIndex Apps = AppIndex.Build(["Outlook", "Google Chrome", "Spotify", "Mail Merge Wizard"],
        new Dictionary<string, string> { ["Outlook"] = "o.lnk", ["Google Chrome"] = "c.lnk", ["Spotify"] = "s.lnk", ["Mail Merge Wizard"] = "m.lnk" });

    private static readonly UnderstandData Data = UnderstandData.Load();

    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("open mail", IntentAction.OpenApp, "Outlook")]
    [InlineData("switch to mail", IntentAction.SwitchApp, "Outlook")]
    [InlineData("open my music", IntentAction.OpenApp, "Spotify")]
    [InlineData("open vs code", IntentAction.OpenApp, "Visual Studio Code")] // from data/, as before
    [InlineData("open code", IntentAction.OpenApp, "Spotify")] // the user's own wins
    public void Open_and_switch_to_work_with_them(string said, IntentAction action, string app)
    {
        var files = new UserFiles(null);
        files.Apps.Set(null, new("Outlook", "Mail"));
        files.Apps.Set(null, new("Spotify", "my music"));
        files.Apps.Set(null, new("Spotify", "code"));
        var data = EngineParts.LoadSettings(new VoiceOptions(), Apps, _ => { }, files);
        var speech = new SpeechResult
        {
            TMs = 1000, UtteranceId = 1, Text = said, Confidence = 0.97, Words = [.. said.Split(' ').Select((w, i) => new WordInfo(w, i * 200, i * 200 + 180, 0.97))], Activation = Activation.PushToTalk,
            EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "typed",
        };
        var intent = new UnderstandPipeline(data, new SystemClock()).Process(speech, ScreenReading.Empty(1, 0)).intent!;
        Assert.Equal((action, app), (intent.Action, intent.Args["app"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("mail", "Outlook", null)]
    [InlineData("Outlook", "Outlook", null)] // of no use, but it does no harm
    [InlineData("word", "Outlook", "“word” opens Word already.")]
    [InlineData("spotify", "Outlook", "“spotify” opens Spotify already.")]
    [InlineData("chrome", "Google Chrome", null)]
    [InlineData("code", "Outlook", null)] // Visual Studio Code is not on this PC
    [InlineData("music", "Outlook", "“music” opens Spotify already.")]
    [InlineData("music", "Spotify", null)]
    [InlineData("copy", "Outlook", "“copy” is a command already.")]
    [InlineData("Show numbers", "Outlook", "“Show numbers” is a command already.")]
    [InlineData("it", "Outlook", "“it” is a command already.")]
    [InlineData(" ", "Outlook", "Type a short name first.")]
    [InlineData("42", "Outlook", "“42” has no letters in it.")]
    [InlineData("the one for my mail", "Outlook", "“the one for my mail” is too long. Use up to 3 words.")]
    public void A_name_that_means_something_else_is_refused(string say, string app, string? why) =>
        Assert.Equal(why, AppNameRules.WhyNot(say, app, [new AppShortName("Spotify", "music")], Apps, Data));

    [Fact]
    public async Task They_are_in_a_file_that_can_be_read()
    {
        var path = Path.Combine(_folder, AppShortNames.FileName);
        var names = new AppShortNames(path);
        AppShortName mail = new("Outlook", "mail"), music = new("Spotify", "music");
        names.Set(null, mail);
        names.Set(null, music);
        names.Set(mail, new("Outlook", "post"));
        names.Set(null, new("Google Chrome", "Music")); // taken over
        await names.Saved;
        Assert.Contains("\"say\": \"post\"", File.ReadAllText(path));
        Assert.Equal([new("Outlook", "post"), new("Google Chrome", "Music")], new AppShortNames(path).All);
        Assert.True(names.Remove(new("Outlook", "post")));
        Assert.False(names.Remove(new("Outlook", "post")));
        Assert.Equal(5, names.Version);
        await names.Saved;

        File.WriteAllText(path, "[{\"app\":\"\",\"say\":\"x\"},{\"app\":\"Word\"},{\"app\":\"Word\",\"say\":\"letters\"}]");
        Assert.Equal([new("Word", "letters")], new AppShortNames(path).All);
        File.WriteAllText(path, "{ not json");
        var broken = new AppShortNames(path);
        Assert.True(broken.CouldNotBeRead);
        broken.Set(null, mail);
        await broken.Saved;
        Assert.Equal((false, "{ not json"), (broken.CouldNotBeRead, File.ReadAllText(path + ".bad")));
    }

    [Fact]
    public void One_that_was_removed_from_the_PC_is_known()
    {
        Assert.True(AppNameRules.IsInstalled("Outlook", Apps));
        Assert.True(AppNameRules.IsInstalled("Notepad", Apps)); // Block 10 knows this one itself
        Assert.False(AppNameRules.IsInstalled("Winamp", Apps));
    }
}
