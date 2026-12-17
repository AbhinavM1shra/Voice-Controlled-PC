using Assistant.Contracts;
using Assistant.Voice.Tests.Support;

namespace Assistant.Voice.Tests;

/// <summary>
/// Feedback round 3, step 0 (17 Dec 2026): "--replay-text", a session's heard words typed again through Part 2 as
/// it is now. The records it writes are feedback.utterance records like a live run's.
/// </summary>
public class FeedbackReplayTests
{
    private static FeedbackUtterance Logged(int id, string heard, string typedThen, string? unboosted = null, double conf = 0.9) => new()
    {
        TMs = 1000 * id, Session = "s1", UtteranceId = id, IntentId = id, App = new FeedbackApp("Notepad.exe", "Notepad"), EndReason = EndReason.MaxLength,
        Confidence = conf, Heard = heard.Split(' ').Select(w => new FeedbackHeardWord(w, conf, false)).ToList(), TypedText = typedThen,
        Typed = null, Dropped = [], BoostedText = unboosted is null ? null : heard, UnboostedText = unboosted, UnboostedMs = unboosted is null ? null : 100,
        Status = ActionStatus.Done,
    };

    private static async Task<IReadOnlyList<FeedbackUtterance>> Type(FeedbackUtterance logged) =>
        await new FeedbackReplay(Fixtures.Data, Fixtures.Data.Config.Feedback, "s1-replay")
            .TypeAsync(FeedbackReplay.Speech(logged), logged.App, FeedbackReplay.Unboosted(logged));

    [Fact]
    public async Task The_heard_words_are_typed_as_Block_7_types_them_now()
    {
        // Session 20261215-170734-eae8, utterance 2: typed "1 crore ₹20 lakh" and "quarter to eight" then.
        var typed = Assert.Single(await Type(Logged(2,
            "Rahu and Ananya will join the call at quarter to eight. The flat cost 1 crore 20 lakh rupees.",
            "Rahu and Ananya will join the call at quarter to eight. The flat cost 1 crore ₹20 lakh.")));

        Assert.Equal("Rahu and Ananya will join the call at 7:45. The flat cost ₹1,20,00,000.", typed.TypedText);
        Assert.Equal(("s1-replay", 2, EndReason.MaxLength, "Notepad"), (typed.Session, typed.UtteranceId, typed.EndReason, typed.App.Name));
        Assert.Equal(19, typed.Heard.Count); // the heard words stay as they were heard
        Assert.Equal([8, 9, 10], Assert.Single(typed.Typed!, t => t.Text == "7:45.").Heard); // "quarter to eight."
        ContractSchema.AssertValid(typed);
    }

    [Fact]
    public async Task The_decode_without_hotwords_that_was_logged_still_colours_a_word()
    {
        var typed = Assert.Single(await Type(Logged(1, "Send it to Riya today", "Send it to Riya today.", unboosted: "Send it to Priya today")));
        Assert.Equal(Doubt.Yellow, typed.Typed!.Single(t => t.Text == "Riya").Doubt);
        Assert.Equal(Doubt.None, typed.Typed!.Single(t => t.Text == "Send").Doubt);
    }

    [Fact]
    public async Task A_session_file_in_and_a_session_file_out()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"feedback-replay-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "s1.jsonl");
            var output = Path.Combine(dir, "out", "s1.jsonl");
            File.WriteAllLines(input,
            [
                ContractJson.Serialize(Logged(1, "Sales grew by 5% in 2026.", "Sales grew by five% in 2026.")),
                ContractJson.Serialize(Logged(2, "Um", "", conf: 0.9)), // a filler: nothing to type
                ContractJson.Serialize(Logged(3, "Noted.", "Noted.")),
            ]);
            var console = new StringWriter();

            Assert.Equal(0, await FeedbackReplay.RunAsync(input, output, Fixtures.Data, console));

            var typed = File.ReadAllLines(output).Select(l => Assert.IsType<FeedbackUtterance>(ContractJson.Deserialize(l))).ToList();
            Assert.Equal(["Sales grew by 5% in 2026.", "Noted."], typed.Select(t => t.TypedText));
            Assert.Contains("1 utterance(s) typed nothing", console.ToString());
            Assert.Equal(1, await FeedbackReplay.RunAsync(Path.Combine(dir, "none.jsonl"), output, Fixtures.Data, console));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_option_takes_two_files()
    {
        Assert.Null(VoiceOptions.Parse([]).ReplayText);
        Assert.Equal(("in.jsonl", "out.jsonl"), VoiceOptions.Parse(["--replay-text", "in.jsonl", "out.jsonl"]).ReplayText);
        Assert.Throws<ArgumentException>(() => VoiceOptions.Parse(["--replay-text", "in.jsonl"]));
    }
}
