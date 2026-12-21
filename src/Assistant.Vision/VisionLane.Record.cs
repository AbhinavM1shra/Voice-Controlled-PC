using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 8 (--gesture-record): the numbers-only stream, demo/output/vision/&lt;session&gt;-stream.jsonl. A vision.frame
/// line per camera frame (with --gesture=mouse, per pointer sample): presence, head angles, blendshape scores, the
/// hand's class, scores and pinch, speech, the switches, the cursor, and the calibrated ranges when they change.
/// Never an image and never landmarks. VisionReplay runs a stream through the gesture machines again.
/// </summary>
public sealed partial class VisionLane
{
    private VisionStreamWriter? _stream;
    private IReadOnlyDictionary<string, GestureRange>? _recordedRanges;
    private bool _rangesWritten;

    /// <summary>The stream's file (null without --gesture-record).</summary>
    public string? StreamPath => _stream?.Path;

    private void StartRecording()
    {
        if (!Flag.Record) return;
        try
        {
            _stream = new VisionStreamWriter(VisionStreamWriter.DefaultPath(_root, _log.Session));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _say($"The gesture stream is not written: {e.Message}", true);
        }
    }

    private void Record(FrameResult result, bool speaking, bool gesturesOn, bool calibrating)
    {
        if (_stream is not { } stream) return;
        var ranges = _faces?.Ranges;
        var changed = !_rangesWritten || !ReferenceEquals(ranges, _recordedRanges);
        _recordedRanges = ranges;
        _rangesWritten = true;
        stream.Write(VisionStream.Frame(_log.Session, stream.Next(), result.FrameTMs, result.Face, result.Hand, speaking, gesturesOn, State.PointerOn,
            calibrating, Cursor.Position(), changed ? ranges ?? new Dictionary<string, GestureRange>() : null, result.FacesSeen));
    }

    /// <summary>--gesture=mouse: a frame per pointer sample, no face, no hand.</summary>
    private void RecordMouse(long tMs, (int X, int Y) at)
    {
        if (_stream is not { } stream || _engine is not null) return;
        stream.Write(VisionStream.Frame(_log.Session, stream.Next(), tMs, null, null, Speaking(tMs), State.GesturesOn, State.PointerOn, false, at, null));
    }
}
