using Assistant.Act.Platform.Windows;

namespace Assistant.Act.Tests;

public class DefaultBrowserTests
{
    [Theory]
    [InlineData("ChromeHTML", "Google Chrome")]
    [InlineData("MSEdgeHTM", "Microsoft Edge")]
    [InlineData("FirefoxURL-308046B0AF4A39CB", "Firefox")]
    [InlineData("SomethingElse", null)]
    [InlineData(null, null)]
    public void The_browser_chosen_in_Windows_has_a_name(string? id, string? name) => Assert.Equal(name, DefaultBrowser.NameOf(id));
}
