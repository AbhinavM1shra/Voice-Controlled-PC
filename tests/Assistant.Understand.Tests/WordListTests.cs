using System.Text;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Files;

namespace Assistant.Understand.Tests;

/// <summary>Stage 4 of the new UI, step 4: what may become a word of the user, lists in files, and the hints for the recogniser.</summary>
public sealed class WordListTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-understand-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("Raunak", "rownak|ro nak", null)]
    [InlineData("  Navi   Mumbai ", "navy mumbai", null)]
    [InlineData("AI", "", null)] // the word itself may be short
    [InlineData("राहुल", "", null)]
    [InlineData("Raunak", "will", "“will” is an everyday word, so this would change it everywhere.")]
    [InlineData("Raunak", "rownak|Right now", "“Right now” is only everyday words, so this would change them everywhere.")]
    [InlineData("Raunak", "ro", "“ro” is too short. Use at least 3 letters.")]
    [InlineData("Raunak", "r-o", "“r-o” is too short. Use at least 3 letters.")]
    [InlineData("Raunak", "one two three four five six seven eight nine", "“one two three four five six se…” is too long. Use up to 8 words and 64 letters.")]
    [InlineData("Will", "", "“Will” is an everyday word, so this would change it everywhere.")]
    [InlineData("", "", "Type the word first.")]
    [InlineData("...", "", "There is no letter in “...”.")]
    public void Bad_entries_are_stopped_with_a_reason(string word, string sounds, string? why) =>
        Assert.Equal(why, WordRules.Check(word, sounds.Split('|', StringSplitOptions.RemoveEmptyEntries)).Why);

    /// <summary>Why everyday words are stopped: they would be changed in every sentence.</summary>
    [Fact]
    public void An_everyday_word_would_be_changed_everywhere()
    {
        var user = new UserVocabulary();
        user.Add("Will", []);
        var formatter = new DictationFormatter(UnderstandData.Load().Formatting with { User = user });
        Assert.Equal("I Will go.", formatter.Format("I will go.").Text);
    }

    [Fact]
    public void Limits_have_a_reason_too()
    {
        Assert.Contains("up to 64 letters", WordRules.Check(new string('a', 65), []).Why);
        Assert.Contains("Use up to 16", WordRules.Check("Raunak", [.. Enumerable.Range(0, 17).Select(i => $"rownak{i}")]).Why);
        var full = Enumerable.Range(0, 500).Select(i => new UserTerm($"name{i}", [])).ToList();
        var (add, left) = WordRules.Check([new("Raunak", ["rownak"]), new("name7", ["naym"])], full);
        Assert.Equal("name7", Assert.Single(add).Term); // one that is there can still get a sound
        Assert.Equal(new LeftOut("Raunak", "Your list is full: 500 words."), Assert.Single(left));
    }

    [Fact]
    public void A_list_says_what_is_new_and_what_is_left_out()
    {
        UserTerm[] have = [new("Karthik", ["car tick"])];
        var (add, left) = WordRules.Check(
        [
            new("Raunak", ["rownak", "will"]), new("karthik", []), new("Karthik", ["car tick", "cartick"]), new("Will", []), new("Raunak", ["ronak"]), new("raunak", ["Rownak"]),
        ], have);
        Assert.Equal(["Raunak=rownak,ronak", "Karthik=cartick"], add.Select(t => $"{t.Term}={string.Join(',', t.SoundsLike)}"));
        Assert.Equal(["Raunak = will", "karthik", "Will"], left.Select(l => l.Text));
    }

    [Theory]
    [InlineData("a.txt", "Raunak\r\n\r\n  Navi Mumbai  \nKarthik = car tick, cartick\n", "Raunak=|Navi Mumbai=|Karthik=car tick,cartick")]
    [InlineData("a.txt", "Bengaluru, India\n", "Bengaluru, India=")] // in a text file a comma is a comma
    [InlineData("a.csv", "Word,Sounds like\r\nRaunak,\"rownak, ronak\"\r\nKarthik\r\n", "Raunak=rownak,ronak|Karthik=")]
    [InlineData("a.csv", "Raunak;rownak;ronak\nKarthik = car tick;\n;;\n", "Raunak=rownak,ronak|Karthik=car tick")] // as Excel writes it in Germany
    [InlineData("a.csv", "\"Say \"\"hi\"\"\"\tsay high\n", "Say \"hi\"=say high")]
    [InlineData("a.CSV", "'=Sum\n'+91\n'quoted'\n", "=Sum=|+91=|'quoted'=")]
    public void One_word_on_each_line(string name, string text, string expected)
    {
        var path = Path.Combine(_folder, name);
        foreach (var encoding in (Encoding[])[new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode])
        {
            File.WriteAllText(path, text, encoding);
            Assert.Equal(expected, string.Join('|', WordFiles.Read(path).Terms.Select(t => $"{t.Term}={string.Join(',', t.SoundsLike)}")));
        }
    }

    /// <summary>Excel's plain "CSV": the PC's old character set, where é is one byte.</summary>
    [Fact]
    public void An_old_file_is_read_with_the_character_set_of_the_PC()
    {
        var path = Path.Combine(_folder, "a.csv");
        File.WriteAllBytes(path, [(byte)'R', (byte)'e', (byte)'n', 0xE9, (byte)'\n']);
        var old = CodePagesEncodingProvider.Instance.GetEncoding(0)!;
        Assert.Equal(old.GetString([(byte)'R', (byte)'e', (byte)'n', 0xE9]), Assert.Single(WordFiles.Read(path).Terms).Term);
    }

    [Fact]
    public void Other_files_are_refused_in_plain_words()
    {
        Assert.Contains("save it as a CSV file", Why("a.xlsx", [(byte)'P', (byte)'K', 3, 4]));
        Assert.Contains("save it as a CSV file", Why("a.csv", [0xD0, 0xCF, 0x11, 0xE0]));
        Assert.Contains("no text", Why("a.txt", [1, 0, 0, 0, 2]));
        Assert.Contains("Not a Hex words file", Why("a.hexwords", "Raunak"u8.ToArray()));

        string Why(string name, byte[] bytes)
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, bytes);
            return Assert.Throws<InvalidDataException>(() => WordFiles.Read(path)).Message;
        }
    }

    [Theory]
    [InlineData("words.csv")]
    [InlineData("words.hexwords")]
    public void A_copy_can_be_brought_in_again(string name)
    {
        UserTerm[] terms = [new("Raunak", ["rownak", "ro nak"]), new("राहुल ₹", []), new("=Sum", []), new("O'Brien, \"Bob\"", ["oh brian"]), new("+Plus", [])];
        var path = Path.Combine(_folder, name);
        WordFiles.Write(path, terms);
        Assert.Equal(terms.Select(Line), WordFiles.Read(path).Terms.Select(Line));
        static string Line(UserTerm t) => $"{t.Term}|{string.Join('|', t.SoundsLike)}";
    }

    [Fact]
    public void Excel_runs_nothing_in_our_files()
    {
        Assert.Equal("\"'=1+1\",\"'-5\",\"'@a\",₹5,\"a, b\"\r\n", Csv.Write([["=1+1", "-5", "@a", "₹5", "a, b"]]));
        var path = Path.Combine(_folder, "a.csv");
        WordFiles.Write(path, [new("₹", [])]);
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path)[..3]); // or Excel reads ₹ and Hindi wrong
    }

    [Fact]
    public void Only_the_last_50_words_are_hints_and_all_are_fixes()
    {
        var user = new UserVocabulary();
        for (var i = 1; i <= 60; i++) user.Add($"Name{i}", [$"naym{i}x"]);
        var rules = UnderstandData.Load().Formatting with { User = user };
        var hints = rules.Hotwords.Where(h => h.StartsWith("Name", StringComparison.Ordinal)).ToList();
        Assert.Equal((50, "Name60", "Name11"), (hints.Count, hints[0], hints[^1]));
        Assert.Equal("Ask Name1.", new DictationFormatter(rules).Format("Ask naym1x.").Text);
    }

    [Fact]
    public void A_sound_can_go_alone_and_takes_a_learnt_word_with_it()
    {
        var user = new UserVocabulary();
        user.Add("Raunak", ["rownak", "ronak"], learned: true);
        user.Add("Karthik", ["car tick"]);
        Assert.False(user.RemoveSpelling("Raunak", "other"));
        Assert.True(user.RemoveSpelling("raunak", "Rownak"));
        Assert.Equal(["ronak"], user.Terms[0].SoundsLike);
        Assert.True(user.RemoveSpelling("Raunak", "ronak"));
        Assert.True(user.RemoveSpelling("Karthik", "car tick"));
        Assert.Equal(["Karthik"], user.Terms.Select(t => t.Term)); // the user has added this one
    }

    [Fact]
    public void A_forgotten_correction_counts_from_the_start()
    {
        var pairs = new CorrectionPairs();
        var pair = new Correction("Raunak", "rownak");
        pairs.Record([pair]);
        Assert.True(pairs.Forget("raunak", "ROWNAK"));
        Assert.False(pairs.Forget("Raunak", "rownak"));
        Assert.Empty(pairs.All);
        Assert.Empty(pairs.Record([pair]));
        Assert.Equal([pair], pairs.Record([pair]));
    }
}
