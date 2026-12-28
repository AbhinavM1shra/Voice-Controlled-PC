using Assistant.Contracts;

namespace Assistant.Understand.Assist;

/// <summary>Who asked for a pause.</summary>
public enum PauseBy { Nobody, Said, TakenOver }

/// <summary>
/// act.pause_plans (23 Dec 2026): the stops and pauses of a session, in one place so that they can be tested without a
/// microphone. Every utterance and every plan step remembers <see cref="Generation"/> from when it was heard; what was
/// heard before a stop or a takeover never acts. A takeover holds the plan for "continue"; a stop ends it, also when the
/// person moves the mouse just after saying it.
/// </summary>
public sealed class PlanHold(SlmEscalation plans, IClock clock)
{
    private readonly Lock _gate = new();
    private int _generation; // goes up at every stop (spoken, the bar's button) and every takeover
    private int _endedAt;    // the generation of the last stop that was not a takeover
    private PauseBy _asked;  // a pause asked for and not yet taken

    public int Generation
    {
        get { lock (_gate) return _generation; }
    }

    /// <summary>A stop or a takeover came after <paramref name="generation"/> was read.</summary>
    public bool StoppedSince(int generation) => Generation != generation;

    /// <summary>A stop that was not a takeover came after <paramref name="generation"/> was read.</summary>
    public bool EndedSince(int generation)
    {
        lock (_gate) return _endedAt > generation;
    }

    /// <summary>"stop": everything ends, a pause that was asked for too.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _asked = PauseBy.Nobody;
            _endedAt = ++_generation;
        }
    }

    /// <summary>The person took the mouse or keyboard. <paramref name="hold"/>: the plan is kept.</summary>
    public void TakeOver(bool hold)
    {
        lock (_gate)
        {
            if (hold) _asked = PauseBy.TakenOver;
            _generation++;
        }
    }

    /// <summary>"pause": the plan is held before its next step.</summary>
    public void Ask()
    {
        lock (_gate)
        {
            if (_asked == PauseBy.Nobody) _asked = PauseBy.Said;
        }
    }

    /// <summary>The pause asked for and not yet taken.</summary>
    public PauseBy Asked
    {
        get { lock (_gate) return _asked; }
    }

    /// <summary>The pause was taken, or found nothing to hold.</summary>
    public PauseBy Clear()
    {
        lock (_gate)
        {
            var asked = _asked;
            _asked = PauseBy.Nobody;
            return asked;
        }
    }

    /// <summary>A pause that found no plan to hold is over, so it does not hold a later one.</summary>
    public void ClearIfIdle(bool asking)
    {
        if (asking || !plans.AnyQueued) Clear();
    }

    /// <summary>
    /// A pause was asked for: the plan is held after this step's result instead of going on. Nobody: it goes on.
    /// </summary>
    public async Task<PauseBy> AfterAsync(ActionResult result, int generation)
    {
        await RestReadAsync(result.IntentId).ConfigureAwait(false);
        var asked = AskedSince(generation);
        if (asked == PauseBy.Nobody) return PauseBy.Nobody;
        if (!CanHold(result.IntentId))
        {
            plans.Forget(result.IntentId); // it ends here: no repair and no second look after a pause or with the mouse taken
            return PauseBy.Nobody;
        }
        // Its last step ran: there is nothing to hold; it ends as it would have (a step it still adds is held before it is sent).
        if (asked == PauseBy.Said && result.Status is ActionStatus.Done or ActionStatus.Already && !plans.HasMore(result.IntentId)) return PauseBy.Nobody;
        return plans.Pause(result, clock) ? Clear() : PauseBy.Nobody;
    }

    /// <summary>A pause was asked for: this step of a plan is held instead of sent. Nobody: it is not held.</summary>
    public async Task<PauseBy> BeforeAsync(Intent intent, int generation)
    {
        await RestReadAsync(intent.IntentId).ConfigureAwait(false);
        return AskedSince(generation) != PauseBy.Nobody && CanHold(intent.IntentId) && plans.Pause(intent, clock) ? Clear() : PauseBy.Nobody;
    }

    /// <summary>"pause" while a plan's step waits for a yes or no: the plan is held, and the step asks again after "continue".</summary>
    public async Task<bool> QuestionAsync(Intent asked)
    {
        if (plans.Paused is not null) await plans.RestReadAsync(asked.IntentId).ConfigureAwait(false);
        return CanHold(asked.IntentId) && plans.Pause(asked, clock);
    }

    /// <summary>A stop since the words were heard ends what they asked for: nothing of it is held.</summary>
    private PauseBy AskedSince(int generation)
    {
        lock (_gate) return _endedAt > generation ? PauseBy.Nobody : _asked;
    }

    /// <summary>A command of one step never takes the place of the plan that is paused already.</summary>
    private bool CanHold(int intentId) => plans.Paused is null || plans.IsLong(intentId);

    /// <summary>
    /// With a plan paused already, whether a request that started early (slm.stream_lines) has more than one step decides
    /// which of the two is kept: the end of the model's answer is waited for, as the next step would.
    /// </summary>
    private Task RestReadAsync(int intentId) => Asked != PauseBy.Nobody && plans.Paused is not null ? plans.RestReadAsync(intentId) : Task.CompletedTask;
}
