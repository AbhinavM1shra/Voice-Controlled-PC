using System.Collections.Concurrent;

namespace Assistant.Voice.Tests;

/// <summary>When the field a dictation went into is read again (20 Dec 2026, dictation.learn_corrections).</summary>
public sealed class CorrectionWatchTests
{
    private sealed class Field(string? text) : IWatchedField
    {
        private int _reads;
        public volatile string? Now = text;
        public volatile bool Focused = true;
        public int Reads => _reads;
        public string? Text() { Interlocked.Increment(ref _reads); return Now; }
        public bool HasFocus() => Focused;
    }

    private readonly ConcurrentQueue<(string Before, string Inserted, string After)> _learnt = new();

    private CorrectionWatch Watch(Field? field) => new(() => field, (b, i, a) => _learnt.Enqueue((b, i, a)))
    {
        Landing = TimeSpan.FromMilliseconds(300),
        Pause = TimeSpan.FromMilliseconds(60),
        Idle = TimeSpan.FromSeconds(30),
        Tick = TimeSpan.FromMilliseconds(20),
    };

    private static async Task Read(Field field)
    {
        for (var i = 0; i < 250 && field.Reads == 0; i++) await Task.Delay(20);
        await Task.Delay(50); // key times have the clock's 16 ms steps
    }

    [Fact]
    public async Task An_edit_is_compared_when_the_field_loses_the_keyboard()
    {
        var field = new Field("Ask rownak.");
        using var watch = Watch(field);
        var done = watch.Typed("Ask rownak.");
        await Read(field);
        field.Now = "Ask Raunak.";
        watch.OnKey();
        await Task.Delay(300);
        field.Focused = false;
        await done.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("Ask rownak.", "Ask rownak.", "Ask Raunak."), Assert.Single(_learnt));
    }

    [Fact]
    public async Task Speaking_again_ends_it_at_once()
    {
        var field = new Field("Ask rownak.");
        using var watch = Watch(field);
        var done = watch.Typed("Ask rownak.");
        await Read(field);
        field.Now = "Ask Raunak.";
        watch.OnKey();
        watch.Finish();
        await done.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(_learnt);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_read_again()
    {
        var field = new Field("Ask rownak.");
        using var watch = Watch(field);
        var done = watch.Typed("Ask rownak.");
        await Read(field);
        field.Now = "changed by the app";
        await Task.Delay(200);
        watch.Finish();
        await done.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, field.Reads);
        Assert.Empty(_learnt);
    }

    [Fact]
    public async Task A_sent_message_keeps_what_was_read_before_it()
    {
        var field = new Field("Ask rownak.");
        using var watch = Watch(field);
        var done = watch.Typed("Ask rownak.");
        await Read(field);
        field.Now = "Ask Raunak.";
        watch.OnKey();
        for (var i = 0; i < 250 && field.Reads < 2; i++) await Task.Delay(20);
        await Task.Delay(50);
        field.Now = "";
        watch.OnKey();
        await done.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Ask Raunak.", Assert.Single(_learnt).After);
    }

    [Fact]
    public async Task Nothing_is_watched_where_the_words_cannot_be_seen()
    {
        foreach (var field in new[] { null, new Field(null), new Field("something else") })
        {
            using var watch = Watch(field);
            await watch.Typed("Ask rownak.").WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Empty(_learnt);
    }
}
