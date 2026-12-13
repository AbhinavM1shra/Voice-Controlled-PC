namespace VoicePc.Recognition.Sherpa;

/// <summary>
/// The sherpa-onnx provider string for CPU inference, optionally with ONNX Runtime's worker-thread
/// spinning turned off.
/// </summary>
/// <remarks>
/// <para>ONNX Runtime's intra-op worker threads spin while waiting for work by default. Moonshine
/// Voice found speech-to-text up to 10× slower on Windows on Intel hybrid CPUs (P- and E-cores, like
/// the Core Ultra 7) until it stopped the spinning and sized its threads to the performance cores
/// (moonshine-ai/moonshine issue #129, release 0.1.6). sherpa-onnx 2.0.3 forwards ONNX Runtime
/// session settings from a provider config file ("cpu:&lt;file&gt;", keys prefixed with
/// "SessionConfig."), which is how the same settings are applied here.</para>
/// <para>sherpa-onnx ends the process when that file cannot be opened, so it is written before any
/// recogniser is created and never deleted.</para>
/// </remarks>
public static class SherpaProvider
{
    private static readonly object Gate = new();
    private static string? noSpinPath;

    /// <summary>"cpu", or "cpu:&lt;config&gt;" with spinning off.</summary>
    public static string Cpu(bool allowSpinning)
    {
        if (allowSpinning)
        {
            return "cpu";
        }
        lock (Gate)
        {
            if (noSpinPath is null || !File.Exists(noSpinPath))
            {
                string dir = Path.Combine(Path.GetTempPath(), "voicepc");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "ort-no-spin.cfg");
                File.WriteAllText(path,
                    "# Written by VoicePc: stop ONNX Runtime worker threads spinning (see SherpaProvider).\n" +
                    "SessionConfig.session.intra_op.allow_spinning=0\n" +
                    "SessionConfig.session.inter_op.allow_spinning=0\n");
                noSpinPath = path;
            }
            return "cpu:" + noSpinPath;
        }
    }
}
