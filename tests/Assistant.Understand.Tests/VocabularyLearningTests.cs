using System.Text;
using Assistant.Contracts;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;

namespace Assistant.Understand.Tests;

/// <summary>Tech terms, the user's own words, .hexwords files and learning from corrections (20 Dec 2026).</summary>
public sealed class VocabularyLearningTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"words-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        File.Delete(_file);
        File.Delete(_file + ".bad");
    }

    private static readonly FormattingRules Shipped = FormattingRules.Load(UnderstandData.DefaultDirectory);

    private static string Format(string text, FormatContext? context = null) => new DictationFormatter(Shipped).Format(text, context).Text;

    [Theory]
    [InlineData("The a p i is down.", "The API is down.")]
    [InlineData("The A. P. I. is down.", "The API is down.")]
    [InlineData("The a.p.i is down.", "The API is down.")]
    [InlineData("Merge a p r now.", "Merge a PR now.")]
    [InlineData("Open the p r s.", "Open the PRs.")]
    [InlineData("What a I said.", "What a I said.")]
    [InlineData("Push it to github.", "Push it to GitHub.")]
    [InlineData("The apis and the api's limits.", "The APIs and the API's limits.")]
    [InlineData("My id is in ram.", "My id is in ram.")]
    [InlineData("My i d is here.", "My ID is here.")]
    [InlineData("Run `ssh` or ssh.", "Run `ssh` or SSH.")]
    public void Tech_terms(string said, string written) => Assert.Equal(written, Format(said));

    [Fact]
    public void Not_in_a_terminal() => Assert.Equal("ssh api", Format("ssh api", new FormatContext(FieldKind.Terminal)));

    [Fact]
    public void A_real_word_is_the_term_only_when_the_term_is_on_screen()
    {
        Assert.Equal("The sequel is slow.", Format("The sequel is slow."));
        Assert.Equal("The SQL is slow.", Format("The sequel is slow.", new FormatContext { OnScreen = ["SQL query 1"] }));
        Assert.Equal("The sequel is slow.", Format("The sequel is slow.", new FormatContext { OnScreen = ["MySQLite"] }));
    }

    [Fact]
    public async Task The_users_words_count_at_once_and_win()
    {
        var user = new UserVocabulary(_file);
        var rules = Shipped with { User = user };
        var formatter = new DictationFormatter(rules);
        Assert.Equal("Ask rownak.", formatter.Format("Ask rownak.").Text);

        Assert.True(user.Add("Raunak", ["rownak"]));
        Assert.False(user.Add("raunak", ["Rownak"])); // known already
        user.Add("gRPC", []);

        Assert.Equal("Ask Raunak.", formatter.Format("Ask rownak.").Text);
        Assert.Equal("Use gRPC.", formatter.Format("Use g r p c.").Text);
        Assert.Contains("Raunak", rules.Hotwords);
        await user.Saved;
        Assert.Equal(2, new UserVocabulary(_file).Terms.Count);
    }

    [Fact]
    public async Task A_damaged_file_is_kept_aside_not_lost()
    {
        File.WriteAllText(_file, "{ not json");
        var user = new UserVocabulary(_file);
        Assert.NotNull(user.Problem);
        user.Add("Raunak", []);
        await user.Saved;
        Assert.Equal("{ not json", File.ReadAllText(_file + ".bad"));
        Assert.Single(new UserVocabulary(_file).Terms);
    }

    // ---- .hexwords ------------------------------------------------------------------------------

    [Fact]
    public void A_hex_words_file_is_read_and_written()
    {
        var read = HexWords.Read(Encoding.UTF8.GetBytes("""
            {"format":"hex.words","version":1,"madeBy":{"app":"Hex","version":"3"},
             "vocabulary":[{"term":"OpenCode","soundsLike":["open  code","..."]},{"term":"Rune"},{"term":"  "}],
             "replacements":[{"heard":"jet hub","write":"GitHub"},{"heard":"um","write":""}]}
            """));
        Assert.Equal(["OpenCode", "Rune", "GitHub"], read.Terms.Select(t => t.Term));
        Assert.Equal(["open code"], read.Terms[0].SoundsLike);
        Assert.Equal(["jet hub"], read.Terms[2].SoundsLike);
        Assert.Equal(3, read.Skipped.Count);

        var again = HexWords.Read(Encoding.UTF8.GetBytes(HexWords.Write(read.Terms)));
        Assert.Equal(read.Terms.Select(t => (t.Term, string.Join('|', t.SoundsLike))), again.Terms.Select(t => (t.Term, string.Join('|', t.SoundsLike))));
        Assert.Empty(again.Skipped);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"format\":\"other\",\"version\":1}")]
    [InlineData("{\"format\":\"hex.words\"}")]
    [InlineData("{\"format\":\"hex.words\",\"version\":1,\"version\":2}")]
    public void Anything_else_is_refused(string json) => Assert.Throws<InvalidDataException>(() => HexWords.Read(Encoding.UTF8.GetBytes(json)));

    // ---- learning from corrections -----------------------------------------------------------------

    private static string Found(string before, string inserted, string after) =>
        string.Join("; ", Corrections.Find(before, inserted, after).Select(c => $"{c.Heard} -> {c.Term}"));

    [Theory]
    [InlineData("Hi. Please ask rownak about it.", "Please ask rownak about it.", "Hi. Please ask Raunak about it.", "rownak -> Raunak")]
    [InlineData("we use open code here", "we use open code here", "we use OpenCode here", "open code -> OpenCode")]
    [InlineData("ask rownak chowdry now", "ask rownak chowdry now", "ask Raunak Chowdhuri now", "rownak chowdry -> Raunak Chowdhuri")]
    [InlineData("ask them tomorrow", "ask them tomorrow", "ask them today", "")]                    // an ordinary word
    [InlineData("old rownak. new words here", "new words here", "old Raunak. new words here", "")]  // not the dictated text
    [InlineData("kit is here", "kit is here", "Kit is here", "")]                                   // only a capital
    [InlineData("the plan is good", "the plan is good", "", "")]                                    // sent: the field is empty
    [InlineData("one two three four five", "one two three four five", "Completely Other Words Are Written Now", "")]
    public void Only_a_name_in_place_of_dictated_words(string before, string inserted, string after, string pairs) =>
        Assert.Equal(pairs, Found(before, inserted, after));

    [Fact]
    public void A_long_document_is_compared_only_where_it_changed()
    {
        var rest = string.Join(' ', Enumerable.Range(0, 3000).Select(i => $"w{i}"));
        Assert.Equal("rownak -> Raunak", Found($"{rest} ask rownak now {rest}", "ask rownak now", $"{rest} ask Raunak now {rest}"));
    }

    [Fact]
    public async Task The_same_fix_twice_is_learnt()
    {
        var pair = new Correction("Raunak", "rownak");
        var first = new CorrectionPairs(_file);
        Assert.Empty(first.Record([pair]));
        await first.Saved;
        Assert.Equal([pair], new CorrectionPairs(_file).Record([pair])); // remembered across runs
    }

    [Theory]
    [InlineData("Raunak", "rownak", true)]
    [InlineData("Claude", "cloud", true)]
    [InlineData("OpenCode", "open code", false)] // only everyday words: never learnt on its own
    [InlineData("Will", "will", false)]
    [InlineData("Microsoft", "apple pie", false)]
    [InlineData("a@b.com", "ab com", false)]
    public void Only_what_could_be_a_mishearing(string term, string heard, bool safe) => Assert.Equal(safe, CorrectionPairs.Safe(new(term, heard)));
}
