using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 7: the pointing history takes the head pointer while the camera is on, and "click this" uses whichever moved last.</summary>
public class Step7Tests
{
    private static readonly ControlRef Save = new("Save", "Button", [100, 100, 40, 30], [ControlPattern.Invoke], true);
    private static readonly ControlRef Open = new("Open", "Button", [300, 100, 40, 30], [ControlPattern.Invoke], true);

    [Fact]
    public void A_still_mouse_sampled_between_head_moves_did_not_move()
    {
        var history = new PointerHistory(10, 60);
        history.Add(new PointerSample(0, 500, 500, PointerSource.Mouse, null));
        history.Add(new PointerSample(16, 120, 110, PointerSource.Head, Save));
        history.Add(new PointerSample(33, 500, 500, PointerSource.Mouse, null));   // the mouse where it was
        history.Add(new PointerSample(50, 125, 112, PointerSource.Head, Save));
        history.Add(new PointerSample(66, 500, 500, PointerSource.Mouse, null));
        Assert.Equal(PointerSource.Head, history.LastMoved);
        Assert.Equal(PointerSource.Head, history.MovedLast(66));
        history.Add(new PointerSample(83, 520, 500, PointerSource.Mouse, null));   // now the mouse moves
        Assert.Equal(PointerSource.Mouse, history.LastMoved);
        Assert.Equal(PointerSource.Mouse, history.MovedLast(90));
        Assert.Equal(PointerSource.Head, history.MovedLast(70));                    // as it was at 70 ms
        Assert.Null(new PointerHistory(10, 60).MovedLast(100));
    }

    [Fact]
    public void Click_this_resolves_from_the_head_s_samples_when_the_head_moved_last()
    {
        var history = new PointerHistory(10, 60);
        // The mouse rests on Open; the head points at Save around the word.
        for (long t = 0; t <= 1000; t += 16)
        {
            history.Add(new PointerSample(t, 320, 115, PointerSource.Mouse, Open));
            history.Add(new PointerSample(t + 8, 118 + (int)(t / 200), 114, PointerSource.Head, Save));
        }
        var source = history.MovedLast(1000);
        Assert.Equal(PointerSource.Head, source);
        var word = new DeicticWord(DeixisSlot.This, "this", 700, 900);
        var (from, to) = DeixisResolver.Window(word, GestureConfig.Default.Deixis);
        var outcome = DeixisResolver.Resolve(word, history.Between(from, to, source), GestureConfig.Default.Deixis, null);
        Assert.Equal(PointerSource.Head, outcome.Source);
        Assert.Equal("Save", outcome.Control?.Name);
        // The same samples, read as the mouse's: Open. Which pointer is used matters.
        Assert.Equal("Open", DeixisResolver.Resolve(word, history.Between(from, to, PointerSource.Mouse), GestureConfig.Default.Deixis, null).Control?.Name);
    }
}
