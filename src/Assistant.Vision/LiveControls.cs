using System.Collections.Concurrent;
using System.Diagnostics;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Block 12's controls of the window in front, kept current while --gesture runs (Step 2): read again
/// gesture.deixis.controls_debounce_ms after the last UI Automation event (focus moved, a window opened, the
/// window's structure changed), when another window comes to the front, and every few seconds regardless. It has a
/// UI Automation thread of its own (its own WindowsPlatform), so its reads never wait behind the per-utterance read
/// or Block 10. A control another window covers is left out when it matters (<see cref="IsVisible"/>: the element
/// at its centre must be it or one of its children). The per-utterance read is unchanged.
/// </summary>
public sealed class LiveControls : IDisposable
{
    /// <summary>The controls are read again at least this often, events or not.</summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromSeconds(3);

    private readonly WindowsPlatform _platform;
    private readonly LiveScreenModel _model;
    private readonly TimeSpan _debounce;
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private readonly ConcurrentDictionary<string, bool> _visible = new(StringComparer.Ordinal);
    private volatile bool _stop;
    private readonly bool _onDemand;
    private int _asked, _answered;
    private volatile IReadOnlyList<ControlRef> _controls = [];
    private long _lastEventTicks;
    private int _dirty = 1;
    private IDisposable? _watch;
    private nint _watched;

    /// <param name="host">The program this runs in, when its own windows can be used by voice.</param>
    /// <param name="onDemand">
    /// Only read when <see cref="Changed"/> is called: for the app without the camera, where "click this" is all that needs them
    /// (24 Dec 2026). Reading every few seconds the whole day took a tenth of a processor core.
    /// </param>
    public LiveControls(IClock clock, int debounceMs, Assistant.Act.Platform.HostProgram? host = null, bool onDemand = false)
    {
        _onDemand = onDemand;
        if (onDemand) debounceMs = 0;
        _platform = new WindowsPlatform(host: host);
        _model = new LiveScreenModel(_platform, clock);
        _debounce = TimeSpan.FromMilliseconds(debounceMs);
        _thread = new Thread(Loop) { IsBackground = true, Name = "Vision live controls", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>The controls of the window in front, as last read.</summary>
    public IReadOnlyList<ControlRef> Controls => _controls;

    /// <summary>The window those controls are in.</summary>
    public nint Window { get; private set; }

    /// <summary>How many reads, and how long the last one took (for :vision).</summary>
    public int Reads { get; private set; }

    public long LastReadMs { get; private set; }

    /// <summary>Bumped with each read: <see cref="IsVisible"/> answers are kept per read.</summary>
    public int Generation { get; private set; }

    /// <summary>
    /// The control the point is on: the smallest targetable control whose rectangle holds it (a button rather than
    /// the toolbar it is on); null over nothing named.
    /// </summary>
    public ControlRef? At(int x, int y) => At(_controls, x, y);

    public static ControlRef? At(IReadOnlyList<ControlRef> controls, int x, int y)
    {
        ControlRef? best = null;
        foreach (var c in controls)
        {
            if (!c.Targetable || !c.Contains(x, y)) continue;
            if (best is null || c.Area < best.Area) best = c;
        }
        return best;
    }

    /// <summary>
    /// The hit test: true when the element at the control's centre is the control or one of its children, so it is
    /// not covered by another window. Asked once per control per read; false when UI Automation does not answer.
    /// </summary>
    public bool IsVisible(ControlRef control)
    {
        var key = $"{Generation}|{control.ControlType}|{control.Name}|{string.Join(',', control.Rect)}";
        return _visible.GetOrAdd(key, _ =>
        {
            try
            {
                var (x, y) = control.Centre;
                var chain = _model.ElementsAt(x, y, TimeSpan.FromMilliseconds(400));
                return chain.Any(e => e.Name == control.Name && e.ControlType == control.ControlType
                    && e.Rect.Length == 4 && Enumerable.Range(0, 4).All(i => Math.Abs(e.Rect[i] - control.Rect[i]) <= 4));
            }
            catch (Exception e) when (e is Assistant.Act.Execution.ActException or InvalidOperationException)
            {
                return false;
            }
        });
    }

    /// <summary>The top-level window at a point, for "close that": its title, its app, and whether it is the one in front.</summary>
    public WindowUnder? WindowUnder(int x, int y)
    {
        var platform = _platform.Platform;
        if (platform.Pointer?.WindowAt(x, y) is not (var handle and not 0)) return null;
        var window = platform.Windows.TopLevelWindows().FirstOrDefault(w => w.Handle == handle);
        if (window is null || platform.Windows.IsOverlay(window.Handle)) return null;
        return new WindowUnder(window.Title, window.ProcessName, handle == platform.Windows.Foreground());
    }

    /// <summary>Asks for a read soon (a UI Automation event, or the lane after it moved the pointer to another window).</summary>
    public void Changed()
    {
        Interlocked.Exchange(ref _lastEventTicks, Stopwatch.GetTimestamp());
        Interlocked.Exchange(ref _dirty, 1);
        Interlocked.Increment(ref _asked);
        _signal.Set();
    }

    /// <summary>Waits until what <see cref="Changed"/> has asked for was read, but not for long.</summary>
    public void WaitForRead(TimeSpan longest)
    {
        var asked = Volatile.Read(ref _asked);
        for (var waited = Stopwatch.StartNew(); Volatile.Read(ref _answered) < asked && waited.Elapsed < longest;) Thread.Sleep(10);
    }

    private void Loop()
    {
        var lastRead = Stopwatch.StartNew();
        while (!_stop)
        {
            if (_onDemand) _signal.WaitOne();
            else _signal.WaitOne(TimeSpan.FromMilliseconds(100));
            if (_stop) break;
            var asked = Volatile.Read(ref _asked);
            try
            {
                var front = _platform.Platform.Windows.SeenInFront();
                if (front != _watched)
                {
                    _watch?.Dispose();
                    _watch = front == 0 || _onDemand ? null : _model.WatchChanges(front, Changed);
                    _watched = front;
                    Interlocked.Exchange(ref _dirty, 1);
                }
                var quiet = Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastEventTicks)) >= _debounce;
                var due = Volatile.Read(ref _dirty) == 1 && quiet && lastRead.Elapsed >= _debounce;
                if (!due && !_onDemand && lastRead.Elapsed < Refresh) continue;
                Interlocked.Exchange(ref _dirty, 0);
                var watch = Stopwatch.StartNew();
                var snapshot = _model.Capture();
                LastReadMs = watch.ElapsedMilliseconds;
                _controls = [.. snapshot.Controls.Select(ControlRef.Of)];
                Window = front;
                Generation++;
                Reads++;
                if (_visible.Count > 2000) _visible.Clear();
                lastRead.Restart();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A window that closed mid-read, UI Automation not answering: the next round tries again.
                lastRead.Restart();
            }
            Volatile.Write(ref _answered, asked);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        _thread.Join(TimeSpan.FromSeconds(3));
        _watch?.Dispose();
        _platform.Dispose();
        _signal.Dispose();
    }
}
