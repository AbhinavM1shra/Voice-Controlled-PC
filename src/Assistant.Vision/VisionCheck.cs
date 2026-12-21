using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Assistant.Vision;

/// <summary>
/// Development only: what tools/vision-check calls, inside its own Python process (pythonnet), to run the lane's
/// trackers on the frames it also gives MediaPipe. Frames come in by address, are copied into one buffer and
/// overwritten by the next; nothing is written anywhere. The answer is numbers (JSON).
/// </summary>
public sealed class VisionCheck : IDisposable
{
    private readonly VisionModels _models;
    private readonly FaceTracker _face;
    private readonly HandTracker? _hand;
    private byte[] _buffer = [];

    /// <param name="devices">Comma-separated, in order: "NPU,GPU,CPU", or one device.</param>
    public VisionCheck(string modelsFolder, string devices, string cacheFolder, bool hands)
    {
        _models = VisionModels.Load(modelsFolder, devices.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), cacheFolder, hands);
        _face = new FaceTracker(_models.FaceDetector, _models.FaceMesh!, _models.Blendshapes, new ModelsConfig());
        if (hands) _hand = new HandTracker(_models.PalmDetector!, _models.HandLandmarks!, _models.Embedder, _models.Classifier, new HandsConfig());
    }

    /// <summary>"name=device" pairs, comma-separated.</summary>
    public string Devices => string.Join(",", _models.Devices.Select(d => $"{d.Key}={d.Value}"));

    /// <summary>Mean ms per model since the last call, "name=ms" pairs.</summary>
    public string TakeTimes() => string.Join(",", _models.TakeMsPerModel().Select(d => $"{d.Key}={d.Value.ToString(CultureInfo.InvariantCulture)}"));

    /// <summary>One BGRA frame at <paramref name="address"/>: the face and hand found, as JSON numbers.</summary>
    public string Process(long address, int width, int height, int stride, long tMs)
    {
        var size = stride * height;
        if (_buffer.Length != size) _buffer = new byte[size];
        Marshal.Copy((nint)address, _buffer, 0, size);
        var frame = new VideoFrame(_buffer, width, height, stride, tMs);
        var face = _face.Process(frame);
        var hand = _hand?.Process(frame);
        var json = new StringBuilder("{");
        if (face is not null)
        {
            json.Append("\"face\":{\"presence\":").Append(N(face.Presence))
                .Append(",\"faces\":").Append(face.Faces)
                .Append(",\"yaw\":").Append(N(face.Pose.Yaw)).Append(",\"pitch\":").Append(N(face.Pose.Pitch)).Append(",\"roll\":").Append(N(face.Pose.Roll))
                .Append(",\"landmarks\":").Append(Array(face.Landmarks))
                .Append(",\"blendshapes\":").Append(Array(face.Blendshapes)).Append('}');
        }
        if (hand is not null)
        {
            if (face is not null) json.Append(',');
            json.Append("\"hand\":{\"presence\":").Append(N(hand.Presence))
                .Append(",\"right\":").Append(N(hand.RightHand))
                .Append(",\"gesture\":\"").Append(hand.Gesture).Append("\",\"score\":").Append(N(hand.GestureScore))
                .Append(",\"pinch\":").Append(N(hand.Pinch))
                .Append(",\"landmarks\":").Append(Array(hand.Landmarks))
                .Append(",\"world\":").Append(Array(hand.World)).Append('}');
        }
        return json.Append('}').ToString();
    }

    private static string N(float value) => value.ToString("0.#####", CultureInfo.InvariantCulture);

    private static string Array(float[] values) => "[" + string.Join(",", values.Select(N)) + "]";

    public void Dispose() => _models.Dispose();
}
