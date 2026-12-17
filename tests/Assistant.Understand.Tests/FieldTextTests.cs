using Assistant.Understand.Feedback;

namespace Assistant.Understand.Tests;

/// <summary>Feedback round 3, step 1a (17 Dec 2026): what an empty field and a used-up one-line field look like.</summary>
public class FieldTextTests
{
    [Theory]
    [InlineData("Address and search bar", "Address and search bar", "Search Google or type a URL", "")] // Chrome's address bar, empty
    [InlineData("Search Google or type a URL", "Address and search bar", "Search Google or type a URL", "")]
    [InlineData("\uFFFC", "Your city", "Your city", "")] // an input box showing its placeholder
    [InlineData("Address and search bar please", "Address and search bar", null, "Address and search bar please")]
    [InlineData("Yes.", "Address and search bar", null, "Yes.")]
    [InlineData("\r", "Text editor", null, "\r")] // a document's own empty text stays
    [InlineData("photo \uFFFC here", "Body", null, "photo \uFFFC here")]
    [InlineData("", "", "", "")]
    public void A_field_reading_as_its_name_or_placeholder_is_empty(string text, string? name, string? placeholder, string shown) =>
        Assert.Equal(shown, FieldText.Shown(text, name, placeholder));

    [Theory]
    [InlineData("claude.ai/chat/c2001171-24a1-480a-b4a0-eca17be5c747", true)] // session 20261215-193759-b1d0
    [InlineData("10.162.3.214:8770", true)] // the address said in 20261215-181113-1536
    [InlineData("https://www.google.com/search?q=cheap+phones", true)]
    [InlineData("youtube.com", true)]
    [InlineData("localhost:5000/index", true)]
    [InlineData("C:/Users/me/page.html", true)]
    [InlineData("10.162.", false)]
    [InlineData("Yes.", false)]
    [InlineData("krish@gmail.com", false)]
    [InlineData("cheap phones under 5.5", false)]
    [InlineData("2.5", false)]
    public void Web_addresses(string text, bool address) => Assert.Equal(address, FieldText.IsWebAddress(text));

    [Theory]
    [InlineData("youtube", "youtube.com", true)]
    [InlineData("youtube.com.", "https://www.youtube.com/", true)]
    [InlineData("yotube.com", "youtube.com", false)] // fixed, not gone there
    [InlineData("youtube", "you tube", false)]
    public void Going_to_a_page_is_told_from_fixing_its_address(string before, string after, bool went) =>
        Assert.Equal(went, FieldText.WentTo(before, after));

    [Theory]
    [InlineData("cheap phones", "w", true)]
    [InlineData("cheap phones", "c", true)] // the first letter is the same by chance
    [InlineData("cheap phones", "cheap fones", false)]
    [InlineData("Riya", "Priya", false)] // a letter put in front
    [InlineData("Riya", "Karthik", true)]
    public void One_change_over_nearly_everything_replaces_the_field(string before, string after, bool whole) =>
        Assert.Equal(whole, FieldText.ReplacedWhole(before, TrackedText.Diff(before, after)!));
}
