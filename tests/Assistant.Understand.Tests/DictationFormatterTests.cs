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
    // The recogniser's digits stay digits (15 Dec 2026: "5%" was typed "five%").
    [InlineData("I have 3 kids.", "I have 3 kids.")]
    [InlineData("We invited twenty five people.", "We invited 25 people.")]
    [InlineData("We invited two hundred and fifty people.", "We invited 250 people.")]
    [InlineData("About two thousand five hundred users signed up.", "About 2,500 users signed up.")]
    [InlineData("The city has two million people.", "The city has 2 million people.")]
    [InlineData("It costs five lakh.", "It costs 5 lakh.")]
    // Sentence start keeps words.
    [InlineData("Twelve people came.", "Twelve people came.")]
    [InlineData("3 people came.", "3 people came.")]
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

    /// <summary>
    /// Feedback round 2, step 3 (15 Dec 2026): what Parakeet heard in the five feedback sessions
    /// (demo/output/feedback, 15 Dec), and what Block 7 should type (demo/feedback-script-v2.md). Parakeet
    /// writes some numbers as digits and some as words; its digits come out unchanged unless a rule applies.
    /// </summary>
    [Theory]
    // Its digits stay: no spelling out ("five%"), no grouping ("9,845,007,136").
    [InlineData("Sales grew by 5% in 2026.", "Sales grew by 5% in 2026.")]
    [InlineData("Call me on 9845007136.", "Call me on 9845007136.")]
    [InlineData("The Think System SR650 and the Yugoslav 7 on Windows 11.", "The Think System SR650 and the Yugoslav 7 on Windows 11.")]
    [InlineData("Our revenue crossed 2 crore this year.", "Our revenue crossed 2 crore this year.")]
    [InlineData("The flat cost 1 crore 20 lakh.", "The flat cost 1 crore 20 lakh.")]
    [InlineData("It sold 5 lakh 20 units.", "It sold 5 lakh 20 units.")]
    [InlineData("We have 3 kids and came 1st.", "We have 3 kids and came 1st.")]
    [InlineData("I paid 5000 dollars for 50000 kg.", "I paid $5,000 for 50000 kg.")]
    [InlineData("Room 330 is free.", "Room 330 is free.")]
    [InlineData("The review meeting is on 14th December at 3:30 pm in room 204 Block B.", "The review meeting is on 14th December at 3:30 PM in room 204 Block B.")]
    // Rupees: Indian grouping, "1 crore 20 lakh" as one figure; one scale word stays.
    [InlineData("The flat costs 1 crore 20 lakh rupees.", "The flat costs ₹1,20,00,000.")]
    [InlineData("The flat cost one crore twenty lakh rupees.", "The flat cost ₹1,20,00,000.")]
    [InlineData("The price is 129,990 rupees.", "The price is ₹1,29,990.")]
    [InlineData("Battery life should be around 18 hours and the price is 129,990 rupees.", "Battery life should be around 18 hours and the price is ₹1,29,990.")]
    [InlineData("Each laptop costs one lakh twenty nine thousand nine hundred ninety rupees.", "Each laptop costs ₹1,29,990.")]
    [InlineData("Each laptop costs 1,29,990 rupees.", "Each laptop costs ₹1,29,990.")]
    [InlineData("Each laptop costs 1,290 rupees.", "Each laptop costs ₹1,290.")]
    [InlineData("It is 2 lakh 50 thousand rupees.", "It is ₹2,50,000.")]
    // 17 Dec 2026 (the script as audio, with "lakh" as a hotword): the amount's end in digits, typed "1 lakh ₹29,990".
    [InlineData("Each laptop costs 1 lakh 29,990 rupees.", "Each laptop costs ₹1,29,990.")]
    [InlineData("It is 1 lakh 29 thousand 990 rupees.", "It is ₹1,29,990.")]
    [InlineData("It is 1 crore 20 lakh 50,000 rupees.", "It is ₹1,20,50,000.")]
    [InlineData("It is a lakh 29,990 rupees.", "It is ₹1,29,990.")]
    [InlineData("It cost 2.5 lakh 500 rupees.", "It cost ₹2,50,500.")]
    [InlineData("It cost 2 million 500,000 dollars.", "It cost $2,500,000.")]
    [InlineData("The price is $1 lakh 29,990 rupees.", "The price is ₹1,29,990.")]
    // Only an amount: without a currency word, and across a comma, they stay apart.
    [InlineData("It sold 1 lakh 29,990 units.", "It sold 1 lakh 29,990 units.")]
    [InlineData("We paid 5 lakh, 20 rupees each.", "We paid 5 lakh, ₹20 each.")]
    // What comes after the scale word in words was dropped: "five lakh twenty rupees" was typed "₹5 lakh".
    [InlineData("It is five lakh twenty rupees.", "It is ₹5,00,020.")]
    [InlineData("It is one lakh nine hundred ninety rupees.", "It is ₹1,00,990.")]
    [InlineData("It cost two million five hundred dollars.", "It cost $2,000,500.")]
    [InlineData("We sold five lakh twenty shirts.", "We sold 500,020 shirts.")]
    [InlineData("The budget is 2.5 lakh rupees.", "The budget is ₹2.5 lakh.")]
    [InlineData("Please bring 12 copies of the report and the budget of 2.5 lakh rupees.", "Please bring 12 copies of the report and the budget of ₹2.5 lakh.")]
    [InlineData("The project budget is five lakh rupees.", "The project budget is ₹5 lakh.")]
    [InlineData("And that was one for fifty lakh rupees.", "And that was one for ₹50 lakh.")]
    [InlineData("Send twelve hundred rupees to Priya by Monday.", "Send ₹1,200 to Priya by Monday.")]
    [InlineData("The flat cost 2 million euros.", "The flat cost €2 million.")]
    // Digits said one by one: three or more are one run; a capital letter before joins them.
    [InlineData("The meeting is at half past ten in room two zero four.", "The meeting is at 10:30 in room 204.")]
    [InlineData("Room number two zero four.", "Room number 204.")]
    [InlineData("Meet me in room two oh four.", "Meet me in room 204.")]
    [InlineData("The code is one oh five.", "The code is 105.")]
    [InlineData("Arjun lives on the second floor of B four zero two.", "Arjun lives on the second floor of B402.")]
    [InlineData("My phone number is nine eight seven six five four two three one zero.", "My phone number is 9876542310.")]
    [InlineData("One of them said it would take two three days.", "One of them said it would take two three days.")]
    [InlineData("One of them said it would take two to three days.", "One of them said it would take two to three days.")]
    // Times: half past, quarter to and past, a colon with a space, no colon at all.
    [InlineData("Rahu and Ananya will join the call at quarter to eight.", "Rahu and Ananya will join the call at 7:45.")]
    [InlineData("The meeting is at half past 10.", "The meeting is at 10:30.")]
    [InlineData("They left at a quarter past six pm.", "They left at 6:15 PM.")]
    [InlineData("Lunch is at quarter to one.", "Lunch is at 12:45.")]
    [InlineData("It was half to nine.", "It was half to nine.")] // not a time
    [InlineData("Let's meet on Friday at three: thirty in the afternoon.", "Let's meet on Friday at 3:30 in the afternoon.")]
    [InlineData("Let's meet on Friday at 3: 30 in the afternoon.", "Let's meet on Friday at 3:30 in the afternoon.")]
    [InlineData("Let's meet on Friday at 3.30 in the afternoon in room 204.", "Let's meet on Friday at 3:30 in the afternoon in room 204.")]
    [InlineData("Let's meet at 330 in the afternoon.", "Let's meet at 3:30 in the afternoon.")]
    [InlineData("At 330 pm we leave.", "At 3:30 PM we leave.")]
    [InlineData("Rahul and Preyavi joined the call at four fifteen.", "Rahul and Preyavi joined the call at 4:15.")]
    [InlineData("The train leaves at nine thirty PM on the fifth of March.", "The train leaves at 9:30 PM on the 5th of March.")]
    [InlineData("Remind Rahul about the meeting on Friday the nineteenth.", "Remind Rahul about the meeting on Friday the 19th.")]
    // "Doctor" before a name.
    [InlineData("Doctor Sandeep Chaudhry will visit Bangladesh next Friday.", "Dr. Sandeep Chaudhry will visit Bangladesh next Friday.")]
    [InlineData("Call doctor Mehta tomorrow.", "Call Dr. Mehta tomorrow.")]
    [InlineData("I saw the doctor Priya recommended.", "I saw the doctor Priya recommended.")]
    [InlineData("The doctor will see you now.", "The doctor will see you now.")]
    [InlineData("Ask the doctor. Priya knows.", "Ask the doctor. Priya knows.")]
    // Counts as before.
    [InlineData("We ordered twenty three chairs and seven tables.", "We ordered 23 chairs and seven tables.")]
    // 17 Dec 2026 merge: his product-name rule writes "Slim seven" as "Slim 7", as the script expects (A19), misheard "Flim" too.
    [InlineData("Order twenty ThinkPad X1 Carbon laptops and four Yoga Flim seven laptops.", "Order 20 ThinkPad X1 Carbon laptops and four Yoga Flim 7 laptops.")]
    public void Parakeets_own_numbers_from_the_feedback_sessions(string heard, string typed) => Assert.Equal(typed, F(heard));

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
    // 17 Dec 2026: the recogniser joins am / pm to the time.
    [InlineData("The train leaves at 9.30pm on the 5th of March.", "The train leaves at 9:30 PM on the 5th of March.")]
    [InlineData("The train leaves at 9:30pm on 5 March.", "The train leaves at 9:30 PM on 5 March.")]
    [InlineData("The train leaves at 9.30p.m. on 5 March.", "The train leaves at 9:30 PM on 5 March.")]
    [InlineData("We leave at 9.30pm. Then we eat.", "We leave at 9:30 PM. Then we eat.")] // the full stop is the sentence's
    [InlineData("Call at 930pm.", "Call at 9:30 PM.")]
    [InlineData("The shop is open 9am to 5pm.", "The shop is open 9 AM to 5 PM.")]
    [InlineData("10am works for me (or 9.30pm).", "10 AM works for me (or 9:30 PM).")]
    [InlineData("It said 13pm and 9.75pm.", "It said 13pm and 9.75pm.")] // not clock times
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
        // The best of 500 for each line, one call at a time: a call is so short that some of them have the processor to themselves, also next to other tests.
        // Many calls together never have.
        var perCallMs = lines.Average(line => Enumerable.Range(0, 500).Min(_ =>
        {
            var at = System.Diagnostics.Stopwatch.GetTimestamp();
            formatter.Format(line);
            return System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
        }));
        output.WriteLine($"{perCallMs:0.000} ms per dictation");
        Assert.True(perCallMs < 1.0, $"{perCallMs:0.000} ms per dictation");
    }
}
