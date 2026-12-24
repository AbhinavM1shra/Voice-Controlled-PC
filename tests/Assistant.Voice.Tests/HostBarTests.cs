using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using VoicePc;
using VoicePc.Speech;
using Mode = Assistant.Contracts.Mode;

namespace Assistant.Voice.Tests;

/// <summary>Stage 6, step 1: the engine with a status bar of the program it runs in. The bar belongs to the program: the engine only shows, hides and feeds it.</summary>
public class HostBarTests : IBarOwner
{
    private readonly BarFeed _feed = new(new AppClock(TimeSpan.Zero));
    private readonly Bar _bar = new();
    private readonly List<string> _news = [];

    void IBarOwner.OnBarChanged() => _news.Add(_bar.IsShown ? "shown" : "hidden");
    void IBarOwner.OnBarClosed() => _news.Add("closed");
    void IBarOwner.OnBarCameBack() => _news.Add("came back");
    void IBarOwner.Print(string line) => _news.Add(line);
    public bool IsStopping { get; set; }

    private static HostBarButtons Buttons { get; } = new()
    {
        TalkKey = "Right Shift", FollowsFocus = false, HandsFree = () => { }, Mode = _ => { }, Stop = () => { }, Undo = () => { }, Answer = (_, _) => { }, TypeIt = _ => { }, AskAgain = _ => { }, CameraOff = () => { }, Help = _ => [], PlaysSound = _ => true,
    };

    [Fact]
    public async Task It_hears_everything_also_while_it_is_hidden_and_a_question_brings_it_back()
    {
        var keeper = new HostBarKeeper(_feed, this, _bar, Buttons);
        Assert.Same(Buttons, _bar.Connected);
        await keeper.ShowAsync();
        await keeper.ShowAsync();
        _feed.ModeChanged(Mode.Dictation, chosen: true);
        keeper.Hide();
        _feed.ModeChanged(Mode.Command, chosen: true);
        Assert.Equal((false, 2), (keeper.IsShown, _bar.Got.Count));
        _feed.Notice(1, "Only for information.");
        Assert.False(keeper.IsShown);
        _feed.AskAgain(1, "Was that a yes?");
        Assert.True(keeper.IsShown);
        Assert.Equal(["shown", "hidden", "came back"], _news);

        // The user has hidden it with its ✕: that is the program's to say, and the engine finds it so.
        _bar.Show(false);
        Assert.False(keeper.IsShown);
        IsStopping = true;
        _feed.Warn(1, "Too late.");
        Assert.False(keeper.IsShown);

        // The engine ends: the bar stays as it is, and its buttons do nothing.
        IsStopping = false;
        _bar.Show(true);
        await keeper.DisposeAsync();
        await keeper.DisposeAsync();
        var got = _bar.Got.Count;
        _feed.Warn(1, "Nobody hears it.");
        Assert.Equal((true, null, got, 2), (_bar.IsShown, _bar.Connected, _bar.Got.Count, _bar.Connections));
    }

    [Fact]
    public void A_bar_that_throws_does_not_disturb_the_engine()
    {
        _ = new HostBarKeeper(_feed, this, _bar, Buttons);
        var others = new List<SpeechEvent>();
        _feed.Published += others.Add;
        _bar.Breaks = true;
        _feed.ModeChanged(Mode.Dictation, chosen: true);
        _feed.Warn(1, "Something is wrong.");
        Assert.Equal(2, others.Count);
    }

    private sealed class Bar : IHostBar
    {
        public List<SpeechEvent> Got { get; } = [];
        public HostBarButtons? Connected { get; private set; }
        public int Connections { get; private set; }
        public bool Breaks { get; set; }
        public bool IsShown { get; private set; }
        public void Show(bool on) => IsShown = on;

        public void Post(SpeechEvent e)
        {
            if (Breaks) throw new InvalidOperationException("broken");
            Got.Add(e);
        }

        public void Connect(HostBarButtons? buttons) => (Connected, Connections) = (buttons, Connections + 1);
    }
}
