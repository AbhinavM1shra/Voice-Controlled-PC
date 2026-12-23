using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Assistant.Contracts;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Assistant.Vision;

/// <summary>No usable camera (none, or every one busy or refused).</summary>
public sealed class CameraException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The camera (Step 3): Windows MediaCapture with a MediaFrameReader, shared read-only first (so a video call keeps
/// it), exclusive at gesture.camera width x height x fps when sharing fails or gives fewer than min_shared_fps. Frames
/// are scaled by Windows to gesture.camera.width wide (the height keeps the camera's aspect), as BGRA, into a few
/// reused buffers in memory: never written to disk, never sent anywhere. The newest frame waits for the frame
/// thread; one that is replaced before it is taken counts as dropped.
/// </summary>
public sealed class Camera : IAsyncDisposable
{
    private readonly CameraConfig _config;
    private readonly IClock _clock;
    private readonly Lock _gate = new();
    private readonly Stack<byte[]> _free = new();
    private readonly SemaphoreSlim _ready = new(0, 1);
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private VideoFrame? _pending;
    private long _arrived;
    private long _dropped;
    private bool _stopped;

    private Camera(CameraConfig config, IClock clock)
    {
        _config = config;
        _clock = clock;
    }

    /// <summary>What was opened, for vision.session (the configured name, not the device's).</summary>
    public VisionCamera Info { get; private set; } = null!;

    /// <summary>The name in gesture.camera.name (or the app's setting) when no camera has it: then the one in front is used. Null: it was there.</summary>
    public string? Missing { get; private set; }

    public long Arrived => Interlocked.Read(ref _arrived);

    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Opens the camera gesture.camera.name names: "front" is the one on the screen's side, else a name it contains.</summary>
    public static async Task<Camera> OpenAsync(CameraConfig config, IClock clock, CancellationToken cancel)
    {
        var camera = new Camera(config, clock);
        try
        {
            await camera.StartAsync(cancel).ConfigureAwait(false);
            return camera;
        }
        catch
        {
            await camera.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task StartAsync(CancellationToken cancel)
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync().AsTask(cancel).ConfigureAwait(false);
        var colour = groups.Where(g => g.SourceInfos.Any(IsColour)).ToList();
        if (colour.Count == 0) throw new CameraException("No camera found.");
        var group = Pick(colour);
        Exception? sharedError = null;
        try
        {
            if (await TryOpenAsync(group, MediaCaptureSharingMode.SharedReadOnly, cancel).ConfigureAwait(false)) return;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sharedError = e;
        }
        try
        {
            if (await TryOpenAsync(group, MediaCaptureSharingMode.ExclusiveControl, cancel).ConfigureAwait(false)) return;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new CameraException($"The camera did not start: {e.Message.Split('\n')[0].Trim()}" +
                (sharedError is null ? "" : $" (shared: {sharedError.Message.Split('\n')[0].Trim()})"), e);
        }
        throw new CameraException("The camera did not start.");
    }

    private MediaFrameSourceGroup Pick(List<MediaFrameSourceGroup> groups)
    {
        var (index, missing) = Choose(_config.Name, [.. groups.Select(g => (g.DisplayName, g.SourceInfos.Any(s => IsColour(s) && s.DeviceInformation?.EnclosureLocation?.Panel == Panel.Front)))]);
        Missing = missing ? _config.Name : null;
        return groups[index];
    }

    /// <summary>Which camera a name means, and whether it is there: "front", or a part of its name. When it is missing it is the one in front.</summary>
    public static (int Index, bool Missing) Choose(string name, IReadOnlyList<(string Name, bool IsFront)> cameras)
    {
        var front = Math.Max(0, cameras.ToList().FindIndex(c => c.IsFront));
        if (string.Equals(name, "front", StringComparison.OrdinalIgnoreCase)) return (front, false);
        var named = cameras.ToList().FindIndex(c => c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return named >= 0 ? (named, false) : (front, true);
    }

    private static bool IsColour(MediaFrameSourceInfo info) =>
        info.SourceKind == MediaFrameSourceKind.Color && info.MediaStreamType is Windows.Media.Capture.MediaStreamType.VideoPreview or Windows.Media.Capture.MediaStreamType.VideoRecord;

    private async Task<bool> TryOpenAsync(MediaFrameSourceGroup group, MediaCaptureSharingMode mode, CancellationToken cancel)
    {
        var capture = new MediaCapture();
        try
        {
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = group,
                SharingMode = mode,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            }).AsTask(cancel).ConfigureAwait(false);
            var source = capture.FrameSources.Values.Where(s => IsColour(s.Info))
                .OrderBy(s => s.Info.MediaStreamType == Windows.Media.Capture.MediaStreamType.VideoPreview ? 0 : 1).FirstOrDefault();
            if (source is null)
            {
                capture.Dispose();
                return false;
            }
            if (mode == MediaCaptureSharingMode.ExclusiveControl)
            {
                var wanted = source.SupportedFormats
                    .Where(f => f.VideoFormat.Width > 0 && f.FrameRate.Denominator > 0)
                    .OrderBy(f => Math.Abs((int)f.VideoFormat.Width - _config.Width) + Math.Abs((int)f.VideoFormat.Height - _config.Height))
                    .ThenBy(f => Math.Abs(Fps(f) - _config.Fps))
                    .FirstOrDefault();
                if (wanted is not null) await source.SetFormatAsync(wanted).AsTask(cancel).ConfigureAwait(false);
            }
            var format = source.CurrentFormat;
            var fps = Fps(format);
            if (mode == MediaCaptureSharingMode.SharedReadOnly && fps > 0 && fps < _config.MinSharedFps)
            {
                capture.Dispose();
                return false;
            }
            var width = (uint)_config.Width;
            var height = (uint)Math.Max(2, Math.Round((double)_config.Width * format.VideoFormat.Height / Math.Max(1, format.VideoFormat.Width) / 2) * 2);
            var reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8, new BitmapSize { Width = width, Height = height })
                .AsTask(cancel).ConfigureAwait(false);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += OnFrame;
            var status = await reader.StartAsync().AsTask(cancel).ConfigureAwait(false);
            if (status != MediaFrameReaderStartStatus.Success)
            {
                reader.FrameArrived -= OnFrame;
                reader.Dispose();
                capture.Dispose();
                if (mode == MediaCaptureSharingMode.SharedReadOnly) return false;
                throw new CameraException($"The camera did not start ({status}).");
            }
            _capture = capture;
            _reader = reader;
            Info = new VisionCamera(_config.Name, mode == MediaCaptureSharingMode.SharedReadOnly ? "shared" : "exclusive", (int)width, (int)height, Math.Round(fps, 1));
            return true;
        }
        catch
        {
            capture.Dispose();
            throw;
        }
    }

    private static double Fps(MediaFrameFormat format) =>
        format.FrameRate.Denominator == 0 ? 0 : (double)format.FrameRate.Numerator / format.FrameRate.Denominator;

    private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        using var frame = sender.TryAcquireLatestFrame();
        var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (frame is null || bitmap is null) return;
        SoftwareBitmap? converted = null;
        try
        {
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var image = converted ?? bitmap;
            int stride;
            using (var locked = image.LockBuffer(BitmapBufferAccessMode.Read)) stride = locked.GetPlaneDescription(0).Stride;
            var size = stride * image.PixelHeight;
            byte[] buffer;
            lock (_gate)
            {
                if (_stopped) return;
                buffer = _free.Count > 0 && _free.Peek().Length >= size ? _free.Pop() : new byte[size];
            }
            image.CopyToBuffer(buffer.AsBuffer(0, size));
            // When the camera took it: its QPC time, as an age, onto the app clock.
            var age = frame.SystemRelativeTime is { } taken ? QpcNow() - taken : TimeSpan.Zero;
            var arrived = _clock.NowMs;
            var video = new VideoFrame(buffer, image.PixelWidth, image.PixelHeight, stride, arrived - (long)Math.Max(0, age.TotalMilliseconds)) { ArrivedTMs = arrived };
            Interlocked.Increment(ref _arrived);
            lock (_gate)
            {
                if (_pending is { } old)
                {
                    _free.Push(old.Bgra);
                    Interlocked.Increment(ref _dropped);
                }
                _pending = video;
            }
            if (_ready.CurrentCount == 0)
            {
                try
                {
                    _ready.Release();
                }
                catch (SemaphoreFullException)
                {
                }
            }
        }
        finally
        {
            converted?.Dispose();
            bitmap.Dispose();
        }
    }

    private static TimeSpan QpcNow() => TimeSpan.FromSeconds((double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);

    /// <summary>The newest frame, waiting up to <paramref name="wait"/>; null when none came. Give it back with <see cref="Return"/>. The frame thread's call.</summary>
    public VideoFrame? Next(TimeSpan wait)
    {
        if (!_ready.Wait(wait)) return null;
        lock (_gate)
        {
            var frame = _pending;
            _pending = null;
            return frame;
        }
    }

    /// <summary>The frame thread is done with a frame: its buffer is used again (its pixels overwritten).</summary>
    public void Return(VideoFrame frame)
    {
        lock (_gate)
        {
            if (!_stopped && _free.Count < 4) _free.Push(frame.Bgra);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            _pending = null;
            _free.Clear();
        }
        if (_reader is { } reader)
        {
            reader.FrameArrived -= OnFrame;
            try
            {
                await reader.StopAsync().AsTask().ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
            }
            reader.Dispose();
        }
        _capture?.Dispose();
        _ready.Dispose();
    }
}
