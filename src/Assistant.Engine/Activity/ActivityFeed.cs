using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Voice;

/// <summary>
/// Makes one line of the list of each thing that was said. The steps come from Block 8 as they are done, also those that come
/// later: the rest of a longer request, and what was asked about first. What was said while a password box had the keyboard, or
/// while it was paused, is never in the list; voices that Block 3 ignores don't get here.
/// </summary>
internal sealed class ActivityFeed(ActivityList list, TimeProvider? time = null)
{
    /// <summary>Later steps of older ones than this are not waited for.</summary>
    private const int Remembered = 100;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, Said> _said = [];
    private readonly Queue<int> _order = new();
    private readonly Dictionary<int, Intent> _open = [];

    public void Watch(IntentBus bus)
    {
        bus.IntentPublished += Started;
        bus.ResultPublished += Finished;
    }

    /// <summary>Everything that is known at the end of handling an utterance; later steps are added to its line.</summary>
    /// <param name="app">The app that was in front.</param>
    /// <param name="acts">False: --no-act, so nothing was sent on.</param>
    /// <param name="did">What it did, when that was not a step of Block 8.</param>
    public void Heard(SpeechResult speech, IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results, string app, bool acts, string? did = null)
    {
        lock (_gate)
        {
            var said = Of(speech.UtteranceId);
            if (said.IsPrivate) return;
            (said.Heard, said.App, said.Did) = (speech.Text, app, did);
            if (!acts) said.Did ??= ActivityWords.Would([.. results.Select(r => r.Intent).OfType<Intent>().Where(i => i.Kind != IntentKind.None)]);
            if (!acts) said.Text ??= Joined(results.Select(r => r.Intent).OfType<Intent>());
            // What the pipeline says itself when the words were not clear enough.
            said.Unsure |= results.Any(r => r.Intent is { Kind: IntentKind.None } none && none.Args["reason"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var reason) && reason is "unsure" or "noise");
            Put(said);
        }
    }

    /// <summary>Nothing about this utterance is to be in the list, now or later.</summary>
    public void Leave(int utteranceId)
    {
        lock (_gate) Of(utteranceId).IsPrivate = true;
    }

    /// <summary>The user answered what an utterance asked about. The answer is on its line and gets none of its own.</summary>
    public void Answered(int askedUtteranceId, bool yes)
    {
        lock (_gate)
        {
            if (!_said.TryGetValue(askedUtteranceId, out var said) || said.IsPrivate) return;
            said.Answer = yes ? "yes" : "no";
            Put(said);
        }
    }

    // What a button, a key or a gesture does carries the last utterance's id, but nobody said it.
    internal void Started(Intent intent)
    {
        if (intent.Source is not (IntentSource.Speech or IntentSource.SpeechPointer) || intent.Kind == IntentKind.None) return;
        lock (_gate) _open[intent.IntentId] = intent;
    }

    internal void Finished(ActionResult result)
    {
        lock (_gate)
        {
            if (!_open.TryGetValue(result.IntentId, out var intent)) return;
            // One that waits for a yes gets another result later.
            if (result.Status != ActionStatus.NeedsConfirm) _open.Remove(result.IntentId);
            var said = Of(intent.UtteranceId);
            if (said.IsPrivate) return;
            var at = said.Steps.FindIndex(s => s.Intent.IntentId == intent.IntentId);
            if (at >= 0) said.Steps[at] = (intent, result);
            else said.Steps.Add((intent, result));
            said.Unsure |= result.Say?.Key == SayKeys.FailedNotCaught;
            if (said.Heard is not null) Put(said);
        }
    }

    private void Put(Said said) => list.Put(new ActivityEntry(said.Id, said.At, said.Did ?? ActivityWords.Of(said.Steps, said.App), said.Heard!, said.Answer,
        said.Text ?? Joined(said.Steps.Select(s => s.Intent)), said.Unsure));

    private static string? Joined(IEnumerable<Intent> intents) => string.Join(' ', intents.Select(ActivityWords.TextOf).OfType<string>().Select(t => t.Trim())) is { Length: > 0 } text ? text : null;

    private Said Of(int utteranceId)
    {
        if (_said.TryGetValue(utteranceId, out var said)) return said;
        _said[utteranceId] = said = new Said($"{Guid.NewGuid():N}", _time.GetLocalNow());
        _order.Enqueue(utteranceId);
        if (_order.Count > Remembered)
        {
            var old = _order.Dequeue();
            _said.Remove(old);
            foreach (var id in _open.Where(o => o.Value.UtteranceId == old).Select(o => o.Key).ToList()) _open.Remove(id);
        }
        return said;
    }

    private sealed class Said(string id, DateTimeOffset at)
    {
        public string Id => id;
        public DateTimeOffset At => at;
        /// <summary>Null: it is still being handled.</summary>
        public string? Heard { get; set; }
        public string App { get; set; } = "";
        public string? Did { get; set; }
        public string? Text { get; set; }
        public string? Answer { get; set; }
        public bool Unsure { get; set; }
        public bool IsPrivate { get; set; }
        public List<(Intent Intent, ActionResult Result)> Steps { get; } = [];
    }
}
