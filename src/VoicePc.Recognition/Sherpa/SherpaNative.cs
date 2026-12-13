using System.Runtime.InteropServices;
using SherpaOnnx;

namespace VoicePc.Recognition.Sherpa;

/// <summary>
/// The few sherpa-onnx C API functions (c-api.h, v2.0.3) that its C# wrapper does not expose:
/// per-stream hotwords (<c>SherpaOnnxCreateOfflineStreamWithHotwords</c>) and the JSON result, which
/// carries token log-probabilities and TDT durations. Same native library the wrapper loads
/// ("sherpa-onnx-c-api"), and the wrapper's own config struct, so marshalling is identical.
/// </summary>
internal static partial class SherpaNative
{
    private const string Library = "sherpa-onnx-c-api";

    [DllImport(Library)]
    public static extern IntPtr SherpaOnnxCreateOfflineRecognizer(ref OfflineRecognizerConfig config);

    [DllImport(Library)]
    public static extern void SherpaOnnxDestroyOfflineRecognizer(IntPtr recognizer);

    [DllImport(Library)]
    public static extern IntPtr SherpaOnnxCreateOfflineStream(IntPtr recognizer);

    [DllImport(Library)]
    public static extern IntPtr SherpaOnnxCreateOfflineStreamWithHotwords(IntPtr recognizer, [MarshalAs(UnmanagedType.LPUTF8Str)] string hotwords);

    [DllImport(Library)]
    public static extern void SherpaOnnxDestroyOfflineStream(IntPtr stream);

    [DllImport(Library)]
    public static extern void SherpaOnnxAcceptWaveformOffline(IntPtr stream, int sampleRate, float[] samples, int n);

    [DllImport(Library)]
    public static extern void SherpaOnnxDecodeOfflineStream(IntPtr recognizer, IntPtr stream);

    [DllImport(Library)]
    public static extern IntPtr SherpaOnnxGetOfflineStreamResultAsJson(IntPtr stream);

    [DllImport(Library)]
    public static extern void SherpaOnnxDestroyOfflineStreamResultJson(IntPtr json);

    [DllImport(Library)]
    public static extern IntPtr SherpaOnnxGetVersionStr();

    /// <summary>The loaded native library's version, for the start-up banner.</summary>
    public static string Version()
    {
        try
        {
            return Marshal.PtrToStringUTF8(SherpaOnnxGetVersionStr()) ?? "?";
        }
        catch (EntryPointNotFoundException)
        {
            return "?";
        }
    }
}

/// <summary>Facts about the loaded sherpa-onnx native library.</summary>
public static class SherpaRuntime
{
    /// <summary>Version string of the native library (for the start-up banner and traces).</summary>
    public static string Version => SherpaNative.Version();
}
