using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.Wave;
using VoicePc.Activation;
using VoicePc.Activation.Input;
using VoicePc.Audio;
using VoicePc.Platform.Windows.Apps;
using VoicePc.Platform.Windows.Audio;
using VoicePc.Platform.Windows.Focus;
using VoicePc.Platform.Windows.Input;
using VoicePc.Routing;

namespace VoicePc.Listen;

/// <summary>Windows-only pieces of the harness, kept apart so the rest runs anywhere.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsSupport
{
    public static void ListDevices()
    {
        foreach (var d in CaptureDevices.List())
        {
            Console.WriteLine($"{(d.IsDefault ? "*" : " ")} {d.Name}  [{d.State}]");
            Console.WriteLine($"    {d.Id}");
        }
        Console.WriteLine("* = default recording device. Pass an id with --device.");
    }

    public static IAudioSource CreateMicrophone(ListenArgs args) => new WasapiSpeechCapture(new WasapiCaptureOptions
    {
        DeviceId = args.DeviceId,
        Category = args.Category switch
        {
            "default" => CaptureCategory.Default,
            "communications" => CaptureCategory.Communications,
            "raw" => CaptureCategory.Raw,
            _ => CaptureCategory.Speech,
        },
        EngineConversion = args.EngineConversion,
        EventDriven = args.EventDriven,
    });

    public static IDisposable CreateTalkKey(ActivationController activation, ListenArgs args, ConsoleView view, out string keyName, out string? pausedShortcuts)
    {
        var hook = new TalkKeyHook(activation, new PushToTalkOptions
        {
            VirtualKey = args.TalkKey,
            Suppress = args.SuppressTalkKey,
        });
        keyName = hook.KeyName;
        pausedShortcuts = hook.PausedShortcuts;
        if (hook.ShortcutWarning is { } warning)
        {
            view.Info($"[keys] Warning: {warning}");
        }
        string name = keyName;
        hook.KeyUpLost += _ => view.Info($"[keys] {name}'s release never reached this app (a Windows prompt or an admin window had the keyboard); treated it as released.");
        return hook;
    }

    /// <summary>Start-menu app names (a stand-in for Layer 7's app index).</summary>
    public static IReadOnlyList<string> StartMenuAppNames() => StartMenuApps.DisplayNames();

    /// <summary>Follows focus for Layer 4 (a text field means Dictation mode) until Layer 6 provides it.</summary>
    public static IDisposable CreateFocusWatcher(RoutingHost routing, ConsoleView view)
    {
        var watcher = new FocusWatcher();
        watcher.Changed += routing.ReportFocus;
        watcher.Failed += message => view.Info($"[focus] {message}; the mode will not follow focus.");
        watcher.Start();
        return watcher;
    }

    /// <summary>Plays 16 kHz mono audio on the default output and waits for it to finish.</summary>
    public static async Task PlayAsync(float[] samples, CancellationToken cancel)
    {
        byte[] bytes = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        using var stream = new RawSourceWaveStream(bytes, 0, bytes.Length, WaveFormat.CreateIeeeFloatWaveFormat(SpeechAudio.SampleRate, 1));
        await using var player = new WasapiPlayerBuilder().Build();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, _) => done.TrySetResult();
        player.Init(stream);
        player.Play();
        using (cancel.Register(() => player.Stop()))
        {
            await done.Task.ConfigureAwait(false);
        }
    }
}
