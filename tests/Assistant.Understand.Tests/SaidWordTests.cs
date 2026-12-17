using Assistant.Understand.Feedback;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Feedback round 3 (17 Dec 2026 live run, 20261217-181944-39f8): "Rahul." typed over "Fazahul" in the middle of a sentence.</summary>
public class SaidWordTests
{
    [Theory]
    [InlineData("Rahul.", "Fazahul", true, "Rahul")]        // the live run: the full stop was taken out by hand
    [InlineData("Rahul.", "Fazahul", false, "Rahul")]       // a name in hotwords.extra
    [InlineData("Rahul.", "raul,", false, "Rahul,")]
    [InlineData("Canteen.", "candy", false, "canteen")]
    [InlineData("Canteen.", "candy.", false, "canteen.")]   // the old word ended the sentence
    [InlineData("Canteen.", "candy", true, "Canteen")]
    [InlineData("Canteen.", "(candy)?", false, "(canteen)?")]
    [InlineData("Suresh.", "Sure", false, "Suresh")]        // the old word had a capital: perhaps a name
    [InlineData("Lakh.", "lack", false, "lakh")]
    [InlineData("Monday.", "money", false, "Monday")]
    [InlineData("I'm.", "am", false, "I'm")]
    [InlineData("HR.", "hour", false, "HR")]
    [InlineData("B402.", "before", false, "B402")]
    [InlineData("₹500.", "five", false, "₹500")]
    [InlineData("9:30 PM.", "nine", false, "9:30 PM")]
    [InlineData("The canteen.", "candy", false, "the canteen")]
    [InlineData("What?", "that", false, "what")]
    [InlineData(".", "that", false, ".")]
    public void What_was_said_takes_the_old_words_place(string said, string old, bool startsSentence, string typed) =>
        Assert.Equal(typed, SaidWord.Fit(said, old, startsSentence, Run.Data.Config));

    [Theory]
    [InlineData("Rahul.", "Rahul", true)]
    [InlineData("Rahul", "Rahul,", true)]
    [InlineData("\"yes\"", "yes", true)]
    [InlineData("Candy.", "canteen", false)]
    [InlineData("its", "it's", false)]      // inside the word it is another word
    [InlineData("5%", "5", false)]
    [InlineData("canteen", "Canteen", false)]
    [InlineData("Rahul", "Rahul", false)]
    [InlineData("Rahul.", null, false)]
    [InlineData(".", ",", false)]
    public void Only_the_punctuation_changed(string? before, string? after, bool only) => Assert.Equal(only, SaidWord.OnlyPunctuation(before, after));
}
