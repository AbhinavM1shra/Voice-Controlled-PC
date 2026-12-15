using Assistant.Contracts;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Smarter dictation formatting, step 1 (12 Dec 2026): numbers, money, units, times, dates,
/// names and vocabulary decided from context with rules. Input is Block 7's finished text
/// (sentence case, final full stop), as the recogniser plus cleaning would give it.
/// </summary>
public class DictationFormatterTests
{
    private static readonly DictationFormatter Formatter = new(Run.Data.Formatting);

    private static string F(string text, FormatContext? context = null) => Formatter.Format(text, context).Text;

    [Theory]
    // Plain counts: words below ten, digits from ten.
    [InlineData("I have three kids.", "I have three kids.")]
    [InlineData("I have 3 kids.", "I have three kids.")]
    [InlineData("We invited twenty five people.", "We invited 25 people.")]
    [InlineData("We invited two hundred and fifty people.", "We invited 250 people.")]
    [InlineData("About two thousand five hundred users signed up.", "About 2,500 users signed up.")]
    [InlineData("The city has two million people.", "The city has 2 million people.")]
    [InlineData("It costs five lakh.", "It costs 5 lakh.")]
    // Sentence start keeps words.
    [InlineData("Twelve people came.", "Twelve people came.")]
    [InlineData("3 people came.", "Three people came.")]
    // Idioms keep "one".
    [InlineData("No one came to the meeting.", "No one came to the meeting.")]
    [InlineData("This is one of the 15 options.", "This is one of the 15 options.")]
    [InlineData("I want the one on the left.", "I want the one on the left.")]
    [InlineData("Let us do it one by one.", "Let us do it one by one.")]
    [InlineData("We work twenty four seven.", "We work twenty four seven.")]
    // Ranges keep one style.
    [InlineData("Between five and fifteen people.", "Between 5 and 15 people.")]
    [InlineData("It takes three to four days.", "It takes three to four days.")]
    [InlineData("It takes eight to twelve days.", "It takes 8 to 12 days.")]
    // Ordinals.
    [InlineData("She came first.", "She came first.")]
    [InlineData("It is the twenty first century.", "It is the 21st century.")]
    // Decimals and versions.
    [InlineData("The ratio is two point five.", "The ratio is 2.5.")]
    [InlineData("Update to version two point one point three.", "Update to version 2.1.3.")]
    [InlineData("Python three point twelve is out.", "Python 3.12 is out.")]
    public void Numbers(string said, string typed) => Assert.Equal(typed, F(said));

    [Theory]
    [InlineData("It costs five hundred dollars.", "It costs $500.")]
    [InlineData("It costs 500 dollars.", "It costs $500.")]
    [InlineData("It costs 500$.", "It costs $500.")]
    [InlineData("It costs $500.", "It costs $500.")]
    [InlineData("That is ninety nine dollars and fifty cents.", "That is $99.50.")]
    [InlineData("Give me a five dollar bill.", "Give me a $5 bill.")]
    [InlineData("They raised two million dollars.", "They raised $2 million.")]
    [InlineData("The rent is twenty five thousand rupees.", "The rent is ₹25,000.")]
    [InlineData("It was two point five million euros.", "It was €2.5 million.")]
    [InlineData("It is just fifty cents.", "It is just 50 cents.")]
    [InlineData("The dollar fell against the rupee.", "The dollar fell against the rupee.")]
    [InlineData("It costs a few dollars.", "It costs a few dollars.")]
    [InlineData("Thousands of dollars were lost.", "Thousands of dollars were lost.")]
    [InlineData("I lost five pounds.", "I lost 5 pounds.")]
    public void Money(string said, string typed) => Assert.Equal(typed, F(said));

    [Theory]
    [InlineData("Sales grew twenty percent.", "Sales grew 20%.")]
    [InlineData("Sales grew 20 percent.", "Sales grew 20%.")]
    [InlineData("It weighs five kilograms.", "It weighs 5 kg.")]
    [InlineData("It has sixteen gigabytes of memory.", "It has 16 GB of memory.")]
    [InlineData("It is thirty degrees celsius outside.", "It is 30°C outside.")]
    [InlineData("We drove five miles.", "We drove 5 miles.")]
    [InlineData("My son is three years old.", "My son is 3 years old.")]
    [InlineData("She has two degrees in physics.", "She has 2 degrees in physics.")]
    [InlineData("Cut it to 5 mm please.", "Cut it to 5 mm please.")]
    public void Units(string said, string typed) => Assert.Equal(typed, F(said));

    // 15 Dec 2026 live run: the recogniser wrote "2.5 lakh rupees" and Block 7 typed "₹25 lakh":
    // every decimal written in digits lost its point. Words ("two point five") were never affected.
    [Theory]
    [InlineData("The budget of 2.5 lakh rupees.", "The budget of ₹2.5 lakh.")]
    [InlineData("It is 1.5 crore rupees.", "It is ₹1.5 crore.")]
    [InlineData("We need 2.5 lakh.", "We need 2.5 lakh.")]
    [InlineData("It weighs 2.5 kilograms.", "It weighs 2.5 kg.")]
    [InlineData("The rate is 2.5 percent.", "The rate is 2.5%.")]
    [InlineData("It costs 2.5 dollars.", "It costs $2.50.")]
    [InlineData("It costs 12.99 dollars.", "It costs $12.99.")]
    [InlineData("It costs 1,250.50 rupees.", "It costs ₹1,250.50.")]
    [InlineData("Pi is 3.14159.", "Pi is 3.14159.")]
    [InlineData("Version 2.5.1 is out.", "Version 2.5.1 is out.")]
    [InlineData("See you at 5 p.m. tomorrow.", "See you at 5 PM tomorrow.")]
    public void The_recognisers_decimals_keep_their_point(string said, string typed) => Assert.Equal(typed, F(said));

    [Theory]
    [InlineData("Meet me at four thirty pm.", "Meet me at 4:30 PM.")]
    [InlineData("Meet me at 4 30 p.m.", "Meet me at 4:30 PM.")]
    [InlineData("The call is at ten am.", "The call is at 10 AM.")]
    [InlineData("Let us meet at five thirty.", "Let us meet at 5:30.")]
    [InlineData("Wake me at seven oh five am.", "Wake me at 7:05 AM.")]
    [InlineData("It starts at five.", "It starts at five.")]
    [InlineData("I work nine to five.", "I work nine to five.")]
    // 15 Dec 2026 live run: the recogniser put the clock's colon on the hour.
    [InlineData("Let's meet on Friday at three: thirty in the afternoon.", "Let's meet on Friday at 3:30 in the afternoon.")]
    [InlineData("Meet at three: thirty.", "Meet at 3:30.")]
    [InlineData("Call me at four: fifteen pm.", "Call me at 4:15 PM.")]
    [InlineData("Meet at 3: 30.", "Meet at 3:30.")]
    [InlineData("Meet at seven: oh five.", "Meet at 7:05.")]
    // A dot for the colon: a time with am / pm, or between a time cue and a time of day.
    [InlineData("Let's meet on Friday at 3.30 in the afternoon in room 204.", "Let's meet on Friday at 3:30 in the afternoon in room 204.")]
    [InlineData("Meet at 3.30 pm.", "Meet at 3:30 PM.")]
    [InlineData("Call me at 7.45 tonight.", "Call me at 7:45 tonight.")]
    [InlineData("Prices went up by 2.50 in the morning.", "Prices went up by 2.50 in the morning.")]
    [InlineData("It costs 3.30 dollars.", "It costs $3.30.")]
    [InlineData("Pay 3.30 tomorrow.", "Pay 3.30 tomorrow.")]
    // Not a time: no cue word before, or no minutes after the colon.
    [InlineData("Chapter three: thirty days of rain.", "Chapter 3: 30 days of rain.")]
    [InlineData("We need three: milk, eggs and bread.", "We need three: milk, eggs and bread.")]
    public void Times(string said, string typed) => Assert.Equal(typed, F(said));

    [Theory]
    [InlineData("The launch is on June twenty first.", "The launch is on June 21.")]
    [InlineData("The launch is on June twenty first twenty twenty six.", "The launch is on June 21, 2026.")]
    [InlineData("It is due on the twenty first of June.", "It is due on the 21st of June.")]
    [InlineData("It happened in twenty twenty.", "It happened in 2020.")]
    [InlineData("I was born in nineteen ninety five.", "I was born in 1995.")]
    [InlineData("We started in two thousand nineteen.", "We started in 2019.")]
    [InlineData("We will march ten miles.", "We will march 10 miles.")]
    [InlineData("You may two times check.", "You may two times check.")]
    public void Dates(string said, string typed) => Assert.Equal(typed, F(said));

    [Theory]
    [InlineData("I bought a Lenovo ThinkPad X one.", "I bought a Lenovo ThinkPad X1.")]
    [InlineData("I bought a lenovo think pad x one carbon.", "I bought a Lenovo ThinkPad X1 Carbon.")]
    [InlineData("I upgraded to Windows eleven.", "I upgraded to Windows 11.")]
    [InlineData("I want the iPhone fifteen pro max.", "I want the iPhone 15 Pro Max.")]
    [InlineData("It has an RTX forty ninety.", "It has an RTX 4090.")]
    [InlineData("It runs on a Core Ultra seven.", "It runs on a Core Ultra 7.")]
    [InlineData("Use an A four sheet.", "Use an A4 sheet.")]
    [InlineData("The Galaxy S twenty four ultra is out.", "The Galaxy S24 Ultra is out.")]
    [InlineData("See page five for details.", "See page 5 for details.")]
    [InlineData("Go to step two.", "Go to step 2.")]
    [InlineData("I told John two things.", "I told John two things.")]
    [InlineData("We use qwen and open vino on the github repo.", "We use Qwen and OpenVINO on the GitHub repo.")]
    [InlineData("In case one of them fails.", "In case one of them fails.")]
    public void Names(string said, string typed) => Assert.Equal(typed, F(said));

    [Theory]
    [InlineData("The code is four two four two.", "The code is 4242.")]
    [InlineData("Call nine eight oh one two three.", "Call 980123.")]
    [InlineData("Type numeral five.", "Type 5.")]
    [InlineData("I have spelled 12 reasons.", "I have twelve reasons.")]
    [InlineData("One, two, three.", "One, two, three.")]
    public void Codes_and_overrides(string said, string typed) => Assert.Equal(typed, F(said));

    [Fact]
    public void Spreadsheets_and_code_always_get_digits()
    {
        Assert.Equal("Add 3 rows.", F("Add three rows.", new FormatContext(FieldKind.PlainText, "EXCEL")));
        Assert.Equal("Retry 3 times.", F("Retry three times.", new FormatContext(FieldKind.Code, "Code")));
        Assert.Equal("Add three rows.", F("Add three rows.", new FormatContext(FieldKind.RichText, "WINWORD")));
    }

    [Fact]
    public void The_documents_own_style_wins_for_small_counts()
    {
        var digits = new FormatContext(FieldKind.RichText, "WINWORD", "The trip took 3 days and cost a lot. ");
        Assert.Equal("We stayed 4 nights.", F("We stayed four nights.", digits));
        var words = new FormatContext(FieldKind.RichText, "WINWORD", "The trip took three days and 4 nights. ");
        Assert.Equal("We stayed four nights.", F("We stayed four nights.", words));
    }

    [Fact]
    public void Each_rewrite_is_logged()
    {
        var result = Formatter.Format("It costs five hundred dollars and weighs five kilograms.");
        Assert.Equal("It costs $500 and weighs 5 kg.", result.Text);
        Assert.Contains(result.Edits, e => e.Rule == "currency" && e.From == "five hundred dollars" && e.To == "$500");
        Assert.Contains(result.Edits, e => e.Rule == "unit" && e.To == "5 kg");
    }

    [Fact]
    public void Off_changes_nothing() =>
        Assert.Equal("It costs five hundred dollars.", new DictationFormatter(FormattingRules.Off).Format("It costs five hundred dollars.").Text);

    [Theory]
    [InlineData("twenty one", 21)]
    [InlineData("one hundred and five", 105)]
    [InlineData("nineteen hundred", 1900)]
    [InlineData("two thousand twenty six", 2026)]
    [InlineData("three million four hundred thousand", 3_400_000)]
    [InlineData("five lakh", 500_000)]
    public void Number_words_parse(string words, long value)
    {
        var n = NumberWords.Parse(words.Split(' '), 0);
        Assert.NotNull(n);
        Assert.Equal(value, (long)n!.Value);
        Assert.Equal(words.Split(' ').Length, n.End);
    }

    [Fact]
    public void Grouping_is_western_or_indian()
    {
        Assert.Equal("1,000,000", NumberWords.Group("1000000", indian: false));
        Assert.Equal("10,00,000", NumberWords.Group("1000000", indian: true));
        Assert.Equal("twenty-one", NumberWords.ToWords(21));
        Assert.Equal("twenty-first", NumberWords.ToOrdinalWords(21));
        Assert.Equal("23rd", NumberWords.OrdinalDigits(23));
    }
}

public class DictationFormatterSpeedTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Formatting_a_dictation_takes_well_under_a_millisecond()
    {
        var formatter = new DictationFormatter(Run.Data.Formatting);
        string[] lines =
        [
            "It costs five hundred dollars and weighs five kilograms.",
            "I bought a Lenovo ThinkPad X one and an iPhone fifteen pro max on June twenty first twenty twenty six.",
            "We have no idea why the meeting at four thirty pm was moved to the twenty first of June.",
            "Between five and fifteen people came, and one of them paid two million rupees for version two point one.",
        ];
        foreach (var line in lines) formatter.Format(line); // warm up
        var watch = System.Diagnostics.Stopwatch.StartNew();
        const int rounds = 2000;
        for (var n = 0; n < rounds; n++) formatter.Format(lines[n % lines.Length]);
        var perCallMs = watch.Elapsed.TotalMilliseconds / rounds;
        output.WriteLine($"{perCallMs:0.000} ms per dictation");
        Assert.True(perCallMs < 1.0, $"{perCallMs:0.000} ms per dictation");
    }
}
