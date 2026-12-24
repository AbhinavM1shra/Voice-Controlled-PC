using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Files;

namespace Assistant.Voice.Tests;

/// <summary>Stage 4, step 1: one set of the user's files for the engine, the engine after it, and the pages.</summary>
public sealed class UserFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-voice-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task What_changes_is_told_and_is_there_the_next_time()
    {
        var files = new UserFiles(_folder);
        var told = 0;
        files.Changed += () => told++;
        files.Words.Add("Raunak", ["rownak"], learned: true);
        files.Corrections.Record([new Correction("Bengaluru", "bangalaru")]);
        files.Phrases.Save("start new number list", "list_start_numbered");
        Assert.Equal(3, told);
        Assert.True(files.Words.Edit("raunak", "Raunaq", ["ronak", "Raunaq"]));
        Assert.False(files.Words.Edit("Nobody", "Somebody", []));
        await files.Saved;

        Assert.Equal(["correction-pairs.json", "personal_phrases.tsv", "vocabulary.json"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
        var again = new UserFiles(_folder);
        var word = Assert.Single(again.Words.Terms);
        Assert.Equal(("Raunaq", "ronak", true), (word.Term, Assert.Single(word.SoundsLike), word.Learned));
        Assert.Equal(("Bengaluru", "bangalaru", 1), Assert.Single(again.Corrections.All) is var c ? (c.Term, c.Heard, c.Count) : default);
        Assert.Equal([("start new number list", "list_start_numbered")], again.Phrases.Load());
    }

    [Fact]
    public void A_word_can_not_become_another_one_that_is_there()
    {
        var words = new UserFiles(null).Words;
        words.Add("Raunak", []);
        words.Add("Karthik", ["car tick"]);
        Assert.False(words.Edit("Karthik", "raunak", []));
        Assert.True(words.Edit("Karthik", "karthik", [])); // only the capital
        Assert.Equal(["Raunak", "karthik"], words.Terms.Select(t => t.Term));
    }

    /// <summary>"Type that again" also works after the engine has started again.</summary>
    [Fact]
    public void The_last_dictations_outlive_the_engine()
    {
        var files = new UserFiles(null);
        files.HistoryFor(new DictationConfig()).Add("Notepad", "one");
        Assert.Equal("one", files.HistoryFor(new DictationConfig()).Last?.Text);
    }

    /// <summary>Lines that are no phrase stay, and so does a file that can't be read.</summary>
    [Fact]
    public async Task Nothing_the_user_has_is_lost()
    {
        var phrases = Path.Combine(_folder, "personal_phrases.tsv");
        File.WriteAllText(phrases, "# mine\r\nmake it louder\tvolume_up\r\n");
        File.WriteAllText(Path.Combine(_folder, "correction-pairs.json"), "{ not json");
        var files = new UserFiles(_folder);
        files.Phrases.Save("start list", "list_start");
        files.Corrections.Record([new Correction("Raunak", "rownak")]);
        await files.Saved;
        Assert.Equal(["# mine", "make it louder\tvolume_up", "start list\tlist_start"], File.ReadAllLines(phrases));
        Assert.Equal("{ not json", File.ReadAllText(Path.Combine(_folder, "correction-pairs.json.bad")));
    }

    [Fact]
    public async Task A_change_does_not_wait_for_the_disk_and_only_the_last_one_is_written()
    {
        var path = Path.Combine(_folder, "a", "b.txt");
        var file = new UserFile(path);
        for (var i = 1; i <= 300; i++) file.Write($"{i}");
        await file.Written;
        Assert.Equal("300", file.Read());
        Assert.Null(file.Problem);
        file.Write(null);
        await file.Written;
        Assert.Null(file.Read());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!));

        // It can't be written: it says so, and says when it can again.
        var told = 0;
        file.ProblemChanged += () => Interlocked.Increment(ref told);
        Directory.CreateDirectory(path);
        file.Write("x");
        await file.Written;
        Assert.NotNull(file.Problem);
        Directory.Delete(path);
        file.Write("y");
        await file.Written;
        Assert.Equal((null, "y", 2), (file.Problem, file.Read(), told));
    }

    /// <summary>Something that looks for viruses holds the new file for most of a second.</summary>
    [Fact]
    public async Task A_file_that_is_held_for_a_moment_is_written_after_that()
    {
        var file = new UserFile(Path.Combine(_folder, "a.txt"));
        file.Write("one");
        await file.Written;
        // On a thread of its own: on a busy PC "await Task.Delay" can take seconds, and it would be held much longer than meant.
        var holds = new Thread(() =>
        {
            using (new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                file.Write("two");
                Thread.Sleep(700);
            }
        });
        holds.Start();
        holds.Join();
        await file.Written;
        Assert.Equal((null, "two"), (file.Problem, file.Read()));
    }
}
