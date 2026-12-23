using Assistant.App.Engine;
using Assistant.Voice;
using static Assistant.App.Tests.VoiceTests;

namespace Assistant.App.Tests;

/// <summary>Stage 4: the user's own words, in the files that the engine uses at the same time.</summary>
public sealed class YourWordsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task What_is_learned_by_voice_is_in_the_list()
    {
        var files = new UserFiles(_folder);
        files.Words.Add("Karthik", ["car tick", "cartick"]);
        var lists = new RealYourWords(files, _ => { });
        await Until(() => lists.Now.Words.Count == 1);
        Assert.Equal(new Word("Karthik", "car tick, cartick"), lists.Now.Words[0]);

        files.Words.Add("Raunak", ["rownak"], learned: true);
        await Until(() => lists.Now.Words.Count == 2);
        Assert.Equal(new Word("Raunak", "rownak", IsLearned: true), lists.Now.Words[0]); // the last one first

        Assert.Null(await lists.AddAsync(new Word("Bengaluru", " beng a loo roo ,bangalore")));
        Assert.Null(await lists.ChangeAsync("raunak", new Word("Raunaq", "rownak")));
        lists.Remove(new Word("Karthik"));
        await lists.SavedAsync();
        Assert.Equal(["Raunaq|rownak|True", "Bengaluru|beng a loo roo, bangalore|False"],
            new UserFiles(_folder).Words.Terms.Select(t => $"{t.Term}|{string.Join(", ", t.SoundsLike)}|{t.Learned}"));
    }

    /// <summary>Quitting waits for what was changed last.</summary>
    [Fact]
    public async Task What_was_changed_just_before_quitting_is_in_the_file()
    {
        var voice = new RealVoice((_, print) => Made(print, _ => Task.CompletedTask), new VoiceSettings(), files: new UserFiles(_folder));
        _ = voice.YourWords.AddAsync(new Word("Raunak"));
        await voice.StopAsync();
        Assert.Equal("Raunak", Assert.Single(new UserFiles(_folder).Words.Terms).Term);
    }
}
