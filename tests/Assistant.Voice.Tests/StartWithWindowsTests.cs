namespace Assistant.Voice.Tests;

/// <summary>Part C, step 5: "Start with Windows", with a list of our own. Nothing is written on this PC.</summary>
public class StartWithWindowsTests
{
    private sealed class List : IStartList
    {
        public Dictionary<string, string> All { get; } = [];

        public bool IsOff { get; set; }

        public Exception? Refuses { get; set; }

        public string? Get(string name) => All.GetValueOrDefault(name);

        public void Set(string name, string command)
        {
            if (Refuses is { } why) throw why;
            All[name] = command;
        }

        public void Delete(string name) => All.Remove(name);

        public bool IsTurnedOffInWindows(string name) => IsOff;
    }

    [Fact]
    public void On_and_off_are_one_line_in_the_list()
    {
        var list = new List();
        list.All["Other"] = "other.exe";
        var start = new StartWithWindows(list, @"C:\Apps\Voice control\Assistant.App.exe", "TestId");
        Assert.Equal(StartState.Off, start.Now);
        Assert.Null(start.Set(true));
        Assert.Equal("\"C:\\Apps\\Voice control\\Assistant.App.exe\" --in-background", list.All["TestId"]);
        Assert.Equal(StartState.On, start.Now);
        list.IsOff = true;
        Assert.Equal(StartState.TurnedOffInWindows, start.Now);
        Assert.Null(start.Set(false));
        Assert.Equal((StartState.Off, "Other"), (start.Now, Assert.Single(list.All).Key));
        // A copy in another place is not this one.
        list.All["TestId"] = "\"C:\\Old\\Assistant.App.exe\" --in-background";
        Assert.Equal(StartState.Off, start.Now);
    }

    [Fact]
    public void A_copy_for_development_never_goes_into_the_list()
    {
        var list = new List();
        var start = new StartWithWindows(list, null, "TestId");
        Assert.Equal(StartState.NotThisCopy, start.Now);
        Assert.NotNull(start.Set(true));
        Assert.Empty(list.All);
        Assert.Equal(StartState.NotThisCopy, StartWithWindows.OfThisProgram("TestId").Now); // these tests run inside the repository
    }

    [Fact]
    public void When_windows_refuses_it_says_so() =>
        Assert.Equal("Windows didn’t allow it.", new StartWithWindows(new List { Refuses = new UnauthorizedAccessException() }, "x.exe", "TestId").Set(true));
}
