using System.Diagnostics;
using Assistant.Contracts;

namespace Assistant.Act.Platform;

/// <summary>
/// A very small picture of a window (23 Dec 2026, an idea from OpenSkyDrive): the average brightness of each of
/// <see cref="Across"/> x <see cref="Down"/> cells. Enough to say whether anything changed, in memory only, and
/// too coarse to read. Cells under this assistant's own bar are <see cref="Hidden"/> and never compared.
/// </summary>
public sealed class ScreenThumbnail
{
    public const int Across = 64;
    public const int Down = 40;

    /// <summary>A cell changed when its brightness (0 to 255) moved by more than this: a blinking caret does not reach it.</summary>
    public const int CellChange = 16;

    /// <summary>The screen is moving while at least this share of its cells changes from one picture to the next: a spinner or a caret is not moving.</summary>
    public const double MovingShare = 0.015;

    private readonly byte[] _cells;
    private readonly bool[] _hidden = new bool[Across * Down];

    public ScreenThumbnail(byte[] cells)
    {
        if (cells.Length != Across * Down) throw new ArgumentException($"expected {Across * Down} cells, not {cells.Length}", nameof(cells));
        _cells = cells;
    }

    /// <param name="bgra">32-bit pixels, top row first.</param>
    /// <param name="stride">Bytes from one row to the next.</param>
    public static ScreenThumbnail Of(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        var cells = new byte[Across * Down];
        // Every pixel of a small window, every second one each way of a big one: a few milliseconds either way.
        var step = (long)width * height > 1_500_000 ? 2 : 1;
        for (var cy = 0; cy < Down; cy++)
        {
            var top = cy * height / Down;
            var bottom = Math.Max(top + 1, (cy + 1) * height / Down);
            for (var cx = 0; cx < Across; cx++)
            {
                var left = cx * width / Across;
                var right = Math.Max(left + 1, (cx + 1) * width / Across);
                long sum = 0;
                var count = 0;
                for (var y = top; y < bottom; y += step)
                {
                    var row = bgra.Slice(y * stride, width * 4);
                    for (var x = left; x < right; x += step)
                    {
                        // Rec. 601 brightness in 1/256ths.
                        sum += (29 * row[x * 4]) + (150 * row[(x * 4) + 1]) + (77 * row[(x * 4) + 2]);
                        count++;
                    }
                }
                cells[(cy * Across) + cx] = (byte)(sum / count / 256);
            }
        }
        return new ScreenThumbnail(cells);
    }

    /// <summary>Leaves a cell, and the ones around it, out of every comparison: something of ours is drawn there.</summary>
    public void Hide(int column, int row)
    {
        for (var y = Math.Max(0, row - 1); y <= Math.Min(Down - 1, row + 1); y++)
        {
            for (var x = Math.Max(0, column - 1); x <= Math.Min(Across - 1, column + 1); x++) _hidden[(y * Across) + x] = true;
        }
    }

    public bool Hidden(int column, int row) => _hidden[(row * Across) + column];

    /// <summary>How many cells changed since <paramref name="before"/>.</summary>
    public int Changed(ScreenThumbnail before)
    {
        var changed = 0;
        for (var i = 0; i < _cells.Length; i++)
        {
            if (!_hidden[i] && !before._hidden[i] && Math.Abs(_cells[i] - before._cells[i]) > CellChange) changed++;
        }
        return changed;
    }

    /// <summary>Nothing changed at all: for "did the click do anything".</summary>
    public bool SameAs(ScreenThumbnail before) => Changed(before) == 0;

    /// <summary>A good part changed: for "is the screen still moving".</summary>
    public bool MovedSince(ScreenThumbnail before) => Changed(before) >= MovingShare * _cells.Length;
}

/// <summary>Takes the small picture of the window in front.</summary>
public interface IWindowPicture
{
    /// <summary>Null when it cannot be taken: no window in front, minimised, gone, or the secure desktop.</summary>
    ScreenThumbnail? Take();
}

/// <summary>
/// How long to wait for the screen after a step (23 Dec 2026): at least <paramref name="AtLeast"/>, until nothing
/// has moved for <paramref name="StillFor"/>, and never longer than <paramref name="AtMost"/>.
/// </summary>
public sealed record SettleRule(TimeSpan AtLeast, TimeSpan StillFor, TimeSpan AtMost)
{
    /// <summary>Typing and formatting show at once.</summary>
    public static readonly SettleRule Quick = Ms(100, 100, 600);

    /// <summary>Clicks, keys, menus.</summary>
    public static readonly SettleRule Usual = Ms(250, 200, 1200);

    /// <summary>A window that opens or comes to the front, and a page that loads: drawn late and in parts.</summary>
    public static readonly SettleRule Slow = Ms(350, 300, 2500);

    private static SettleRule Ms(int atLeast, int stillFor, int atMost) =>
        new(TimeSpan.FromMilliseconds(atLeast), TimeSpan.FromMilliseconds(stillFor), TimeSpan.FromMilliseconds(atMost));

    /// <summary>The process (without ".exe") is a web browser.</summary>
    public static bool IsBrowser(string process) => Browsers.Contains(process);

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi" };

    /// <summary>The wait after a step, by what it did and the app in front (its process, without ".exe").</summary>
    public static SettleRule For(ActionResult result, string process)
    {
        if (result.Status == ActionStatus.Already) return Quick; // nothing was done
        return result.Action switch
        {
            IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Open or IntentAction.CloseWindow or IntentAction.GoBack => Slow,
            IntentAction.Invoke or IntentAction.ClickNumber when Browsers.Contains(process) => Slow,
            IntentAction.PressKeys when Browsers.Contains(process) && Keys(result).Contains("Enter", StringComparison.OrdinalIgnoreCase) => Slow,
            IntentAction.TypeText or IntentAction.Format or IntentAction.NewLine or IntentAction.NewParagraph or IntentAction.Select or IntentAction.Copy
                or IntentAction.SetValue or IntentAction.SystemGet => Quick,
            _ => Usual,
        };
    }

    private static string Keys(ActionResult result) =>
        result.Say?.Args["keys"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var keys) ? keys : "";
}

/// <summary>How a wait for the screen ended.</summary>
public enum SettleEnd
{
    /// <summary>The screen came to rest.</summary>
    Still,
    /// <summary>It was still moving when the time ran out.</summary>
    Moving,
    /// <summary>No picture could be taken: the fixed wait of before.</summary>
    NoPicture,
    /// <summary>The person said stop.</summary>
    Stopped,
}

/// <param name="Pictures">How many pictures were taken.</param>
public sealed record Settled(SettleEnd End, long Ms, int Pictures);

/// <summary>
/// Looks at the window in front around each step (23 Dec 2026): did the click change anything, and has the screen
/// come to rest. One picture is kept, the one before the last click.
/// </summary>
public sealed class ScreenWatch(IWindowPicture picture)
{
    /// <summary>The wait when no picture can be taken: what every step waited before.</summary>
    public static readonly TimeSpan FixedWait = TimeSpan.FromMilliseconds(350);

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(40);

    private static readonly TimeSpan LatePoll = TimeSpan.FromMilliseconds(150);

    private readonly Lock _lock = new();
    private (int IntentId, ScreenThumbnail Before)? _last;

    /// <summary>The picture before a click.</summary>
    public void Before(int intentId)
    {
        var before = picture.Take();
        lock (_lock) _last = before is null ? null : (intentId, before);
    }

    /// <summary>Whether anything on the screen changed since <see cref="Before"/>. Null when that is not known: no picture then or now, or another click since.</summary>
    public bool? ChangedSince(int intentId)
    {
        ScreenThumbnail before;
        lock (_lock)
        {
            if (_last is not { } last || last.IntentId != intentId) return null;
            before = last.Before;
        }
        return picture.Take() is { } now ? !now.SameAs(before) : null;
    }

    /// <summary>
    /// A step's result with what the screen shows by now: a click that had changed nothing yet when it was checked, and
    /// has since (a page that came late), is a change that was seen. Unchanged: the click ran and nothing changed.
    /// </summary>
    public (ActionResult Result, bool Unchanged) After(ActionResult result)
    {
        if (result.Status != ActionStatus.Done || result.Verified != false) return (result, false);
        return ChangedSince(result.IntentId) switch
        {
            true => (result with { Verified = true }, false),
            false => (result, true),
            null => (result, false),
        };
    }

    /// <summary>True when, <paramref name="within"/> this time after a click, the screen has still not changed. False as soon as it has, or when that is not known.</summary>
    public async Task<bool> StaysUnchangedAsync(int intentId, TimeSpan within, CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (ChangedSince(intentId) != false) return false;
            if (clock.Elapsed >= within) return true;
            await Task.Delay(LatePoll, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Waits as <paramref name="rule"/> says; <paramref name="stopped"/> ends it at once.</summary>
    public async Task<Settled> SettleAsync(SettleRule rule, Func<bool>? stopped = null, CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        ScreenThumbnail? last = null;
        var stillSince = TimeSpan.Zero;
        var pictures = 0;
        while (true)
        {
            if (stopped?.Invoke() == true) return new Settled(SettleEnd.Stopped, clock.ElapsedMilliseconds, pictures);
            var at = clock.Elapsed;
            var now = picture.Take();
            if (now is not null)
            {
                pictures++;
                // Compared with the picture the rest began with, so a slow fade counts as moving too.
                if (last is null || now.MovedSince(last))
                {
                    last = now;
                    stillSince = at;
                }
                if (at >= rule.AtLeast && at - stillSince >= rule.StillFor) return new Settled(SettleEnd.Still, clock.ElapsedMilliseconds, pictures);
            }
            else if (last is not null)
            {
                last = null; // a window went away: whatever comes next is new
                stillSince = at;
            }
            if (pictures == 0 && at >= FixedWait) return new Settled(SettleEnd.NoPicture, clock.ElapsedMilliseconds, 0);
            if (at >= rule.AtMost) return new Settled(SettleEnd.Moving, clock.ElapsedMilliseconds, pictures);
            await Task.Delay(Poll, cancel).ConfigureAwait(false);
        }
    }
}
