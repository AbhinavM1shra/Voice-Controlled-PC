using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>What the thumb held up or down now is for. One hold is for one thing, until the thumb has been away.</summary>
public enum ThumbUse
{
    /// <summary>No thumb up or down.</summary>
    None,
    /// <summary>Yes or no to the question that was open when the thumb came up.</summary>
    Answer,
    /// <summary>Volume: no question was open.</summary>
    Volume,
    /// <summary>Nothing, until the thumb has been away: a question came up or went while it was held, or has only just gone.</summary>
    Ignored,
}

/// <summary>
/// 22 Dec 2026: thumbs up and down answer Block 9's question, and change the volume when there is none. So that a thumb
/// meant for one is never taken for the other, a hold is decided when it starts, and keeps that:
/// <list type="bullet">
/// <item>A question is open: yes or no to that question only. Answered, expired or replaced: nothing more from this hold.</item>
/// <item>None is open: the volume. A question that comes up meanwhile ends it, and is not answered by it: the thumb was
/// not meant for a question not yet asked. The same for a thumb that comes up within <see cref="ReactionMs"/> of the
/// question: nobody reads one that fast.</item>
/// <item>One went in the last hands.volume_after_question_ms: nothing (an answer that came too late is not the volume).</item>
/// </list>
/// The hold ends once the thumb has been away <see cref="ReleaseMs"/> (the camera loses it for a frame now and then).
/// Turning the thumb over is no release. Pure: the thumb and the question in, volume steps out.
/// </summary>
public sealed class ThumbRules(HandsConfig config)
{
    /// <summary>The thumb away this long ends the hold.</summary>
    public const int ReleaseMs = 300;

    /// <summary>A thumb that comes up sooner than this after a question does not answer it.</summary>
    public const int ReactionMs = 300;

    private int? _question;
    private long _openedMs = long.MinValue / 4;
    private long _closedMs = long.MinValue / 4;

    private bool _up;
    private long _sinceMs;
    private long _lastSeenMs;
    private long _nextMs;
    private bool _heldBackSaid;

    public ThumbUse Use { get; private set; }

    /// <summary>The question this hold may answer (<see cref="ThumbUse.Answer"/>), else null.</summary>
    public int? Answers { get; private set; }

    /// <summary>One frame: the thumb up (true), down (false) or neither (null), and the open question's intent id (null: none).</summary>
    /// <param name="clear">
    /// The thumb clearly out and the four fingers down. The volume wants that all through the wait before its first step:
    /// in the recordings a resting hand was read as thumbs up for up to 6.5 s, the thumb hardly out.
    /// </param>
    public TouchpadEvent? Update(bool? up, int? question, GestureSuppressed? whyNot, long tMs, bool clear = true)
    {
        if (question != _question)
        {
            if (question is null) _closedMs = tMs;
            else _openedMs = tMs;
            // Whatever this hold was for, it is not for what is there now.
            if (Use != ThumbUse.None) Ignore();
            _question = question;
        }
        if (up is not { } way)
        {
            if (Use != ThumbUse.None && tMs - _lastSeenMs >= ReleaseMs)
            {
                Use = ThumbUse.None;
                Answers = null;
            }
            return null;
        }
        // Frames missing (the camera stopped for a moment) are the thumb away too.
        if (Use == ThumbUse.None || tMs - _lastSeenMs >= ReleaseMs) Start(way, tMs);
        else if (way != _up || !clear) Turn(way, tMs);
        _lastSeenMs = tMs;
        if (Use != ThumbUse.Volume || !config.Volume || !clear || tMs - _sinceMs < config.VolumeStartMs || tMs < _nextMs) return null;
        var action = way ? TouchpadAction.VolumeUp : TouchpadAction.VolumeDown;
        var held = (int)(tMs - _sinceMs);
        if (whyNot is not null)
        {
            if (_heldBackSaid) return null;
            _heldBackSaid = true;
            return new(TouchpadEvent.GestureOf(action), action, config.VolumeStep, GestureOutcome.Suppressed, whyNot, held, 0);
        }
        _nextMs = tMs + config.VolumeEveryMs - 5;
        return new(TouchpadEvent.GestureOf(action), action, config.VolumeStep, GestureOutcome.Fired, null, held, 0);
    }

    private void Start(bool up, long tMs)
    {
        Turn(up, tMs);
        Answers = null;
        if (_question is { } open && tMs - _openedMs >= ReactionMs)
        {
            Use = ThumbUse.Answer;
            Answers = open;
        }
        else
        {
            Use = _question is null && tMs - _closedMs >= config.VolumeAfterQuestionMs ? ThumbUse.Volume : ThumbUse.Ignored;
        }
    }

    private void Turn(bool up, long tMs)
    {
        _up = up;
        _sinceMs = tMs;
        _nextMs = 0;
        _heldBackSaid = false;
    }

    private void Ignore()
    {
        Use = ThumbUse.Ignored;
        Answers = null;
    }
}
