using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

namespace Assistant.Voice;

/// <summary>The names of the cameras that are there now, and news when that changes. The tests have some without Windows.</summary>
public interface ICameras : IDisposable
{
    /// <summary>Null: not known yet.</summary>
    IReadOnlyList<string>? Now { get; }

    /// <summary>Raised on any thread.</summary>
    event Action? Changed;
}

/// <summary>Windows' cameras, by the names that the lane opens them with. This asks Windows for its list and never opens one.</summary>
public sealed class WindowsCameras : ICameras
{
    private readonly Lock _gate = new();
    private readonly DeviceWatcher? _news;
    private Task _work = Task.CompletedTask;
    private bool _looks, _disposed;

    public WindowsCameras()
    {
        Look(TimeSpan.Zero);
        try
        {
            _news = DeviceInformation.CreateWatcher(DeviceClass.VideoCapture);
            _news.Added += (_, _) => Look(Pause);
            _news.Removed += (_, _) => Look(Pause);
            _news.Updated += (_, _) => Look(Pause);
            _news.Start();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Then the list is the one from the start.
        }
    }

    /// <summary>One camera plugged in is several pieces of news.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);

    public IReadOnlyList<string>? Now { get; private set; }

    public event Action? Changed;

    private void Look(TimeSpan after)
    {
        lock (_gate)
        {
            if (_looks || _disposed) return;
            _looks = true;
            _work = _work.ContinueWith(async _ =>
            {
                await Task.Delay(after).ConfigureAwait(false);
                lock (_gate)
                {
                    _looks = false;
                    if (_disposed) return;
                }
                var now = await ReadAsync().ConfigureAwait(false);
                if (Now is { } before && now.SequenceEqual(before)) return;
                Now = now;
                Changed?.Invoke();
            }, TaskScheduler.Default).Unwrap();
        }
    }

    // As the lane does it (Assistant.Vision.Camera): only those that give a coloured picture.
    internal static async Task<IReadOnlyList<string>> ReadAsync()
    {
        try
        {
            var groups = await MediaFrameSourceGroup.FindAllAsync().AsTask().ConfigureAwait(false);
            return [.. groups.Where(g => g.SourceInfos.Any(s => s.SourceKind == MediaFrameSourceKind.Color && s.MediaStreamType is MediaStreamType.VideoPreview or MediaStreamType.VideoRecord))
                .Select(g => g.DisplayName).Where(n => n.Length > 0).Distinct()];
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try
        {
            if (_news?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) _news.Stop();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
        }
    }
}
