using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Feedback;

namespace Assistant.Voice.Tests;

/// <summary>Stage 6, step 7: when the marks under unsure words come and go.</summary>
public sealed class MarkWatchTests
{
    private sealed class Words(params ScreenBox[] boxes) : IHeldWords
    {
        public IReadOnlyList<IReadOnlyList<ScreenBox>> Boxes { get; } = [.. boxes.Select(b => b.Width > 0 ? (IReadOnlyList<ScreenBox>)[b] : [])];
        public bool Still { get; set; } = true;
        public int Sleeps { get; set; }

        public bool IsStill()
        {
            Thread.Sleep(Sleeps);
            return Still;
        }
    }

    private static readonly ScreenBox Here = new(10, 20, 30, 12), There = new(10, 200, 30, 12);
    private static readonly MarkedWords First = new("field", new object(), 5, [(7, "Ramon", Doubt.Yellow), (40, "Buddha.", Doubt.Red)]);
    private readonly List<string> _shown = [];
    private MarkedWords? _want = First;
    private Words? _held = new(Here, There);
    private readonly MarkWatch _watch;

    public MarkWatchTests() => _watch = new MarkWatch(() => _want, _ => _held, marks => _shown.Add($"{marks.Window}: {string.Join(' ', marks.Marks.Select(m => $"{m.Unsure}@{m.X},{m.Y}"))}"));

    private const string Both = "5: Yes@10,20 Very@10,200", None = "0: ";

    [Fact]
    public void They_come_when_the_words_have_kept_still_for_one_look()
    {
        _watch.Look();
        Assert.Empty(_shown);
        _watch.Look();
        _watch.Look();
        Assert.Equal([Both], _shown);
    }

    [Fact]
    public void When_the_user_scrolls_they_go_at_once_and_come_back_where_the_words_are_then()
    {
        _watch.Look();
        _watch.Look();
        _held!.Still = false;
        _held = new Words(There, new ScreenBox()) { Still = false }; // still scrolling, and the second word is out of sight
        _watch.Look();
        _watch.Look();
        Assert.Equal([Both, None], _shown);
        _held = new Words(There, new ScreenBox());
        _watch.Look();
        _watch.Look();
        Assert.Equal([Both, None, "5: Yes@10,200"], _shown);
    }

    [Fact]
    public void Typing_after_the_words_does_not_make_them_blink_and_typing_before_them_moves_them()
    {
        _watch.Look();
        _watch.Look();
        _want = First with { Words = [.. First.Words] }; // the text was read again: another object, the same places
        _watch.Look();
        _watch.Look();
        Assert.Equal([Both], _shown);

        _want = First with { Words = [(9, "Ramon", Doubt.Yellow), (42, "Buddha.", Doubt.Red)] };
        _held = new Words(Here with { X = 25 }, There);
        _watch.Look();
        _watch.Look();
        Assert.Equal([Both, None, "5: Yes@25,20 Very@10,200"], _shown);
    }

    [Fact]
    public void Nothing_is_marked_in_another_window_or_when_the_app_does_not_say_where_a_word_is()
    {
        _watch.Look();
        _watch.Look();
        _want = null;
        _watch.Look();
        Assert.Equal([Both, None], _shown);
        _want = First;
        _held = null;
        _watch.Look();
        _watch.Look();
        Assert.Equal([Both, None], _shown);
    }

    [Fact]
    public void It_looks_less_often_when_the_app_needs_longer_to_answer()
    {
        Assert.Equal(120, _watch.Next(TimeSpan.FromMilliseconds(2)).TotalMilliseconds);
        Assert.Equal(200, _watch.Next(TimeSpan.FromMilliseconds(10)).TotalMilliseconds);
        Assert.Equal(400, _watch.Next(TimeSpan.FromMilliseconds(50)).TotalMilliseconds);
        _watch.Look(); // found, and shown when they are still there: that is not put off
        Assert.Equal(120, _watch.Next(TimeSpan.FromMilliseconds(50)).TotalMilliseconds);
        _watch.Look();
        Assert.Equal(400, _watch.Next(TimeSpan.FromMilliseconds(50)).TotalMilliseconds);
    }

    [Fact]
    public void An_app_that_is_slow_to_answer_gets_none_and_is_left_alone_for_a_while()
    {
        var (asked, now) = (0, TimeSpan.Zero);
        var slow = new Words(Here, There) { Sleeps = 80 };
        var watch = new MarkWatch(() => _want, _ =>
        {
            asked++;
            return slow;
        }, marks => _shown.Add($"{marks.Marks.Count}")) { Now = () => now };
        for (var i = 0; i < 8; i++) watch.Look();
        Assert.Equal(1, asked);
        Assert.Equal("0", _shown[^1]);
        // It may have been the whole PC that was busy: it is asked again, and when it is still slow only much later.
        now = MarkWatch.Rest;
        for (var i = 0; i < 8; i++) watch.Look();
        Assert.Equal(2, asked);
        now += MarkWatch.Rest;
        watch.Look();
        Assert.Equal(2, asked);
        now += MarkWatch.Rest;
        slow.Sleeps = 0;
        watch.Look();
        watch.Look();
        Assert.Equal((3, "2"), (asked, _shown[^1]));
        // Another field is another matter.
        slow.Sleeps = 80;
        for (var n = 0; n < 5; n++) watch.Look();
        Assert.Equal("0", _shown[^1]);
        _want = First with { Key = "another" };
        slow.Sleeps = 0;
        watch.Look();
        watch.Look();
        Assert.Equal("2", _shown[^1]);
    }
}
