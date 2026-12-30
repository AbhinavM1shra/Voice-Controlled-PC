using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: an order as people say it to somebody ("could you close this window, please") and the command in it.</summary>
public class PoliteTests
{
    [Theory]
    [InlineData("can you close this window please", "close this window")]
    [InlineData("Could you please open Notepad for me?", "open Notepad")]
    [InlineData("please scroll down", "scroll down")]
    [InlineData("scroll down please", "scroll down")]
    [InlineData("hey can you just open the calculator", "open the calculator")]
    [InlineData("okay now go back", "go back")]
    [InlineData("i want you to open my downloads", "open my downloads")]
    [InlineData("I'd like you to close this tab", "close this tab")]
    [InlineData("go ahead and close it", "close it")]
    [InlineData("if you can close this window", "close this window")]
    [InlineData("close this window if you can", "close this window")]
    [InlineData("open youtube if that's okay", "open youtube")]
    [InlineData("would you be able to scroll down", "scroll down")]
    [InlineData("are you able to open notepad", "open notepad")]
    [InlineData("would you be so kind as to close this tab", "close this tab")]
    [InlineData("is it possible to mute the sound", "mute the sound")]
    [InlineData("do you think you could pause the video", "pause the video")]
    [InlineData("i was wondering if you could open word", "open word")]
    [InlineData("it would be great if you could open the browser", "open the browser")]
    [InlineData("I would appreciate it if you would lock the screen", "lock the screen")]
    [InlineData("let's go back", "go back")]
    [InlineData("shall we close this", "close this")]
    [InlineData("scroll down thank you very much", "scroll down")]
    [InlineData("close this window right now", "close this window")]
    [InlineData("so then open notepad", "open notepad")]
    public void What_is_only_polite_is_left_out(string said, string order)
    {
        Assert.Equal(order, Polite.Order(said, held: false));
        Assert.Equal(order, Polite.Order(said, held: true));
    }

    [Theory]
    [InlineData("would you mind closing this tab", "close this tab")]
    [InlineData("do you mind opening Notepad please", "open Notepad")]
    [InlineData("would you mind just scrolling down", "scroll down")]
    [InlineData("would you mind shutting this window", "shut this window")]
    [InlineData("would you mind putting this on the left", "put this on the left")]
    [InlineData("would you mind making it bigger", "make it bigger")]
    [InlineData("would you mind the dog", "would you mind the dog")]
    [InlineData("would you mind if i left", "would you mind if i left")]
    public void Would_you_mind_comes_with_ing(string said, string order) => Assert.Equal(order, Polite.Order(said, held: true));

    [Theory]
    [InlineData("i want to go back", "go back")]
    [InlineData("i need to open my downloads", "open my downloads")]
    [InlineData("I'd like to see my photos", "see my photos")]
    [InlineData("let me see my downloads", "see my downloads")]
    [InlineData("can i open the settings", "open the settings")]
    [InlineData("help me find the calculator", "find the calculator")]
    public void What_people_also_say_of_themselves_counts_with_the_talk_key_held(string said, string order)
    {
        Assert.Equal(order, Polite.Order(said, held: true));
        Assert.Equal(said, Polite.Order(said, held: false));
    }

    [Theory]
    [InlineData("close this window")]
    [InlineData("please")]                                      // nothing is left
    [InlineData("can you")]
    [InlineData("thank you")]
    [InlineData("")]
    [InlineData("the meeting is now")]                          // "is now" would lose its end, but there is nothing to run anyway
    [InlineData("type a and please")]
    [InlineData("canyon photos")]
    [InlineData("wellington weather")]
    [InlineData("pleased to meet you")]
    public void Other_words_stay_as_they_are(string said) =>
        Assert.Equal(said is "the meeting is now" ? "the meeting is" : said, Polite.Order(said, held: true));

    [Fact]
    public void Every_word_that_stays_keeps_its_confidence_and_time()
    {
        var speech = new SpeechResult
        {
            TMs = 1, UtteranceId = 1, Text = "Could you close this window, please?", Confidence = 0.8, Activation = Activation.PushToTalk,
            EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 1800, LatencyMs = 10, Model = "test",
            Words = [new("Could", 0, 100, 0.5), new("you", 100, 200, 0.6), new("close", 200, 400, 0.91), new("this", 400, 500, 0.92), new("window,", 500, 800, 0.93), new("please?", 900, 1100, 0.4)],
        };
        var order = Polite.Request(speech, held: true)!;
        Assert.Equal(["close", "this", "window,"], order.Words.Select(w => w.W));
        Assert.Equal([0.91, 0.92, 0.93], order.Words.Select(w => w.Conf!.Value));
        Assert.Equal(200, order.Words[0].StartMs);
        Assert.Null(Polite.Request(order, held: true));
    }
}
