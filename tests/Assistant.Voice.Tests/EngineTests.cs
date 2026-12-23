using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand.Config;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>
/// Stage 2 of the new UI (23 Dec 2026): the engine's life without a microphone. What it starts is made up here, except in
/// the last two tests.
/// </summary>
[Collection(LogSessionTests)]
public class EngineTests
{
    /// <summary>Starting the real parts begins a new log session, which the tests of the logs compare: never at the same time.</summary>
    public const string LogSessionTests = "log session";

    private readonly List<string> _printed = [];
    private readonly List<EngineState> _states = [];

    /// <summary>An engine that starts these names, each a few milliseconds, and notes when they stop.</summary>
    private VoiceEngine Engine(Func<StopList, CancellationToken, Task> begin, VoiceOptions? options = null)
    {
        var engine = new VoiceEngine(options ?? new VoiceOptions(), new EngineHost { Print = _printed.Add }, async (_, started, stop) =>
        {
            await begin(started, stop);
            return null;
        });
        engine.Changed += () => { lock (_states) _states.Add(engine.State); };
        return engine;
    }

    private static void Add(StopList started, string name, Action? stop = null) =>
        started.Add(name, () => { stop?.Invoke(); return ValueTask.CompletedTask; });

    [Fact]
    public async Task What_was_started_last_stops_first()
    {
        var engine = Engine((started, _) =>
        {
            foreach (var name in (string[])["windows", "session", "model server", "cache log"]) Add(started, name);
            return Task.CompletedTask;
        });
        Assert.Equal(EngineState.NotStarted, engine.State);
        await engine.StartAsync();
        Assert.Equal(EngineState.Ready, engine.State);
        Assert.Empty(engine.Started.Stopped);

        await engine.DisposeAsync();
        Assert.Equal(["windows", "session", "model server", "cache log"], engine.Started.Started);
        Assert.Equal(["cache log", "model server", "session", "windows"], engine.Started.Stopped);
        Assert.Equal([EngineState.Starting, EngineState.Ready, EngineState.Stopping, EngineState.Stopped], _states);
        Assert.Null(engine.Problem);
    }

    [Theory]
    [InlineData(EngineProblemKind.MissingModels, typeof(FileNotFoundException), EngineProblemKind.MissingModels, "The speech models are not on this PC. ")]
    [InlineData(EngineProblemKind.MissingModels, typeof(InvalidDataException), EngineProblemKind.MissingModels, "The speech models are damaged. ")]
    [InlineData(EngineProblemKind.BrokenSettings, typeof(InvalidDataException), EngineProblemKind.BrokenSettings, "A settings file in the data folder can't be read. ")]
    [InlineData(EngineProblemKind.MissingModels, typeof(ArgumentException), EngineProblemKind.Other, "Voice control did not start. ")]
    [InlineData(EngineProblemKind.Other, typeof(FileNotFoundException), EngineProblemKind.Other, "Voice control did not start. ")]
    public async Task A_failed_start_stops_what_had_started_and_says_why(EngineProblemKind starting, Type wrong, EngineProblemKind kind, string text)
    {
        var why = (Exception)Activator.CreateInstance(wrong, "It is not there.")!;
        var engine = Engine((started, _) =>
        {
            Add(started, "windows");
            Add(started, "actions");
            started.Starting = starting;
            throw why;
        });
        // The host gets the exception itself (the console prints it as it always did), and the problem in plain words.
        Assert.Same(why, await Assert.ThrowsAnyAsync<Exception>(() => engine.StartAsync()));
        Assert.Equal(EngineState.Failed, engine.State);
        Assert.Equal(new EngineProblem(kind, text + "It is not there."), engine.Problem);
        Assert.Equal(["actions", "windows"], engine.Started.Stopped);
        Assert.Equal([EngineState.Starting, EngineState.Failed], _states);

        // Stopping it changes nothing, and it does not start again.
        await engine.DisposeAsync();
        Assert.Equal(EngineState.Failed, engine.State);
        Assert.Equal(2, engine.Started.Stopped.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_start_stops_what_had_started(bool byStopping)
    {
        var loading = new TaskCompletionSource();
        var loaded = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();
        var engine = Engine(async (started, stop) =>
        {
            Add(started, "windows");
            stop.Register(cancelled.SetResult);
            loading.SetResult();
            await loaded.Task; // the speech model loads: that can't be interrupted
            Add(started, "speech");
            stop.ThrowIfCancellationRequested();
            Add(started, "session");
        });
        var starting = engine.StartAsync(cancel.Token);
        await loading.Task;
        var stopping = byStopping ? engine.DisposeAsync().AsTask() : cancel.CancelAsync();
        await cancelled.Task;
        if (byStopping) Assert.False(stopping.IsCompleted); // it waits for the start to end
        loaded.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting);
        await stopping;
        Assert.Equal(EngineState.Stopped, engine.State);
        Assert.Null(engine.Problem);
        Assert.Equal(["speech", "windows"], engine.Started.Stopped);
    }

    [Fact]
    public async Task A_stop_in_the_last_moment_of_a_start_still_stops_it()
    {
        var last = new TaskCompletionSource();
        var go = new TaskCompletionSource();
        var engine = Engine(async (started, _) =>
        {
            Add(started, "session");
            last.SetResult();
            await go.Task; // never looks at the token again
        });
        var starting = engine.StartAsync();
        await last.Task;
        var stopping = engine.DisposeAsync().AsTask();
        go.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting);
        await stopping;
        Assert.Equal((EngineState.Stopped, "session"), (engine.State, Assert.Single(engine.Started.Stopped)));
    }

    [Fact]
    public async Task Cancelled_before_the_start_nothing_starts()
    {
        var engine = Engine((started, _) => { Add(started, "windows"); return Task.CompletedTask; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.StartAsync(new CancellationToken(canceled: true)));
        Assert.Equal(EngineState.Stopped, engine.State);
        Assert.Empty(engine.Started.Started);
    }

    [Fact]
    public async Task Stopping_twice_or_at_the_same_time_stops_everything_once()
    {
        var slow = new TaskCompletionSource();
        var engine = Engine((started, _) =>
        {
            Add(started, "windows");
            started.Add("session", () => new ValueTask(slow.Task));
            return Task.CompletedTask;
        });
        await engine.StartAsync();
        var both = Task.WhenAll(engine.DisposeAsync().AsTask(), engine.DisposeAsync().AsTask());
        Assert.Equal(EngineState.Stopping, engine.State);
        Assert.False(both.IsCompleted); // both wait until it has stopped
        slow.SetResult();
        await both;
        await engine.DisposeAsync();
        Assert.Equal(["session", "windows"], engine.Started.Stopped);
        Assert.Equal(1, _states.Count(s => s == EngineState.Stopped));
    }

    [Fact]
    public async Task An_engine_that_never_started_can_be_stopped()
    {
        var engine = Engine((_, _) => Task.CompletedTask);
        await engine.DisposeAsync();
        Assert.Equal(EngineState.Stopped, engine.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync());
    }

    [Fact]
    public async Task Something_that_does_not_stop_is_printed_and_the_rest_stops()
    {
        var engine = Engine((started, _) =>
        {
            Add(started, "windows");
            Add(started, "bar", () => throw new InvalidOperationException("no"));
            Add(started, "cache log");
            return Task.CompletedTask;
        });
        await engine.StartAsync();
        await engine.DisposeAsync();
        Assert.Equal(["cache log", "bar", "windows"], engine.Started.Stopped);
        Assert.Equal("  ! bar did not stop: InvalidOperationException: no", Assert.Single(_printed));
        Assert.Equal(EngineState.Stopped, engine.State);
    }

    [Fact]
    public async Task The_bar_closing_tells_the_host_unless_the_engine_closed_it()
    {
        VoiceEngine engine = null!;
        engine = Engine((started, _) => { Add(started, "bar", () => ((IBarOwner)engine).OnBarClosed()); return Task.CompletedTask; });
        var closed = 0;
        engine.BarClosed += () => closed++;
        await engine.StartAsync();
        ((IBarOwner)engine).OnBarClosed();
        Assert.Equal((1, EngineState.Ready), (closed, engine.State)); // what it means is the host's to say
        await engine.DisposeAsync();
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task No_microphone_is_a_problem_until_there_is_one()
    {
        var engine = Engine((_, _) => Task.CompletedTask);
        await engine.StartAsync();
        var none = new EngineProblem(EngineProblemKind.NoMicrophone, "No working microphone.");
        engine.OnMicrophone(none);
        engine.OnMicrophone(none);
        Assert.Equal((EngineState.Ready, none), (engine.State, engine.Problem)); // it runs on, and listens once there is one
        engine.OnMicrophone(null);
        Assert.Null(engine.Problem);
        Assert.Equal(4, _states.Count); // starting, ready, no microphone, microphone
        await engine.DisposeAsync();
        engine.OnMicrophone(none);
        Assert.Null(engine.Problem);
    }

    [Theory]
    [InlineData(MicrophoneState.NoDevice, "No working microphone. Plug one in.", "No working microphone. Plug one in.")]
    [InlineData(MicrophoneState.AccessDenied, "Windows blocked the microphone.", "Windows blocked the microphone.")]
    [InlineData(MicrophoneState.Reconnecting, null, "The microphone gives no sound.")]
    [InlineData(MicrophoneState.Starting, null, null)]
    [InlineData(MicrophoneState.Capturing, "Speech category", null)]
    [InlineData(MicrophoneState.Stopped, null, null)]
    public void What_Windows_says_about_the_microphone_becomes_the_problem(MicrophoneState state, string? detail, string? problem) =>
        Assert.Equal(problem is null ? null : new EngineProblem(EngineProblemKind.NoMicrophone, problem), EngineParts.MicrophoneProblem(new CaptureStatus(state, "Microphone", null, detail)));

    [Fact]
    public void The_end_of_his_part_with_an_error_is_not_the_same_as_no_microphone()
    {
        Assert.Equal(new EngineProblem(EngineProblemKind.Stopped, "It no longer listens. Pipeline error: no memory"),
            EngineParts.MicrophoneProblem(new CaptureStatus(MicrophoneState.Stopped, null, null, "Pipeline error: no memory")));
        Assert.Null(EngineParts.MicrophoneProblem(new CaptureStatus(MicrophoneState.Stopped, "a.wav", null, "End of file")));
    }

    [Fact]
    public async Task An_error_that_nothing_caught_is_its_problem_until_it_stops()
    {
        var printed = new List<string>();
        var engine = new VoiceEngine(new VoiceOptions { LogPath = null, StartSlm = false }, new EngineHost { Print = printed.Add }, (_, _, _) => Task.FromResult<EngineParts?>(null));
        await engine.StartAsync();
        engine.OnError(new InvalidOperationException("The disk is full."));
        Assert.Equal((EngineState.Ready, new EngineProblem(EngineProblemKind.Stopped, "There was an error. The disk is full.")), (engine.State, engine.Problem));
        Assert.Contains("InvalidOperationException", Assert.Single(printed));
        Assert.Empty(await engine.CheckAsync()); // it has no parts here
        await engine.DisposeAsync();
    }

    /// <summary>After sleep: a tap of the talk key arrives, or it doesn't. The tap is made up here.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_talk_key_answers_when_a_tap_of_it_arrives(bool arrives)
    {
        var activation = new VoicePc.Activation.ActivationController();
        var tapped = new List<int>();
        Assert.Equal(arrives, await TalkKeyCheck.ArrivesAsync(activation, "F9", key =>
        {
            tapped.Add(key);
            if (!arrives) return;
            activation.TalkKeyDown(TimeSpan.Zero, false);
            activation.TalkKeyUp(TimeSpan.Zero);
        }));
        Assert.Equal([0x78], tapped);

        // Held by the user: that is an answer, too. And Caps Lock is never tapped, because it would change what is typed.
        activation.TalkKeyDown(TimeSpan.Zero, false);
        Assert.True(await TalkKeyCheck.ArrivesAsync(activation, "F9", tapped.Add));
        activation.TalkKeyUp(TimeSpan.Zero);
        Assert.True(await TalkKeyCheck.ArrivesAsync(activation, "CapsLock", tapped.Add));
        Assert.Single(tapped);
    }

    [Fact]
    public async Task What_was_switched_is_in_the_options_for_the_next_engine()
    {
        var engine = Engine((_, _) => Task.CompletedTask, new VoiceOptions { TalkKey = "F9" });
        engine.SetActing(false); // before the start, too
        await engine.StartAsync();
        engine.SetHandsFree(true);
        engine.SetLongerRequests(false);
        Assert.Equal(new VoiceOptions { TalkKey = "F9", Act = false, HandsFree = true }, engine.Options);
        Assert.False(engine.LongerRequests);
        await engine.DisposeAsync();
        Assert.False(engine.Options.Act);
    }

    [Fact]
    public async Task Hands_free_is_known_before_the_start_and_news_after_it()
    {
        var engine = Engine((_, _) => Task.CompletedTask, new VoiceOptions { HandsFree = true });
        Assert.True(engine.HandsFree);
        await engine.StartAsync();
        var news = new List<bool>();
        engine.Changed += () => news.Add(engine.HandsFree);
        foreach (var on in (bool[])[true, false, false, true]) engine.OnHandsFree(on);
        Assert.Equal([false, true], news);
        Assert.False(engine.IsBusy);
        await engine.DisposeAsync();
    }

    [Fact]
    public void A_model_server_that_waits_starts_once_and_not_after_the_end()
    {
        var starts = 0;
        var server = new LateModelServer(() => { starts++; return null; });
        server.Start();
        server.Start();
        Assert.Equal(1, starts);
        server.Dispose();

        var late = new LateModelServer(() => { starts++; return null; });
        late.Dispose();
        late.Start();
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task It_says_when_it_sleeps_and_when_it_wakes_up()
    {
        var engine = Engine((_, _) => Task.CompletedTask, new VoiceOptions { TalkKey = "F9" });
        Assert.Equal("F9", engine.TalkKeyName); // known before anything is loaded
        Assert.Equal(["Right Shift", "Caps Lock"], ((string?[])[null, "CapsLock"]).Select(key => Engine((_, _) => Task.CompletedTask, new VoiceOptions { TalkKey = key }).TalkKeyName));
        await engine.StartAsync();
        var news = new List<bool>();
        engine.Changed += () => news.Add(engine.Paused);
        foreach (var mode in (Mode[])[Mode.Command, Mode.Sleep, Mode.Sleep, Mode.Dictation, Mode.Sleep]) engine.OnMode(mode);
        Assert.Equal([true, false, true], news);
        await engine.DisposeAsync();
        Assert.False(engine.Paused);
    }

    [Fact]
    public void The_engine_never_uses_a_console()
    {
        // Everything goes through EngineHost.Print: in an app without a console, a line written there is lost. The whole
        // engine folder's own projects are checked, so that such a line doesn't come in through one of them.
        var folder = Path.GetDirectoryName(typeof(VoiceEngine).Assembly.Location)!;
        var programs = (string[])["Assistant.Voice.dll", "Assistant.Voice.Tests.dll"];
        var own = Directory.GetFiles(folder, "Assistant.*.dll").Concat(Directory.GetFiles(folder, "VoicePc.*.dll")).Where(f => !programs.Contains(Path.GetFileName(f))).ToList();
        Assert.Contains(own, f => Path.GetFileName(f) == "Assistant.Engine.dll");
        Assert.True(UsesConsole(Path.Combine(folder, "Assistant.Voice.dll"))); // the check sees it where it is
        Assert.Equal([], own.Where(UsesConsole).Select(Path.GetFileName));

        static bool UsesConsole(string file)
        {
            using var reader = new PEReader(File.OpenRead(file));
            var types = reader.GetMetadataReader();
            return types.TypeReferences.Select(types.GetTypeReference).Any(t => types.GetString(t.Namespace) == "System" && types.GetString(t.Name) == "Console");
        }
    }

    // ---- The real parts, as far as they go without a microphone --------------------------------

    [Fact]
    public async Task Without_speech_models_the_real_parts_stop_again()
    {
        var empty = Directory.CreateTempSubdirectory("no-models-");
        try
        {
            var printed = new List<string>();
            var engine = new VoiceEngine(new VoiceOptions { ModelsDir = empty.FullName, LogPath = null, StartSlm = false }, new EngineHost { Print = printed.Add, Files = new UserFiles(null) });
            var missing = await Assert.ThrowsAsync<FileNotFoundException>(() => engine.StartAsync());
            Assert.Equal(EngineState.Failed, engine.State);
            Assert.Equal(EngineProblemKind.MissingModels, engine.Problem!.Kind);
            Assert.Contains("silero_vad.onnx", engine.Problem.Text);
            Assert.EndsWith(missing.Message, engine.Problem.Text);
            Assert.Equal(["user files", "model client", "windows", "actions", "intent bus"], engine.Started.Started);
            Assert.Equal(Enumerable.Reverse(engine.Started.Started), engine.Started.Stopped);
            Assert.Equal("Loading Blocks 1-4 (VAD and Parakeet; a few seconds)...", printed[^1]);
        }
        finally
        {
            empty.Delete(recursive: true);
        }
    }

    [WithSpeechModels]
    public async Task The_real_parts_start_listen_and_stop_in_order()
    {
        var silence = Path.Combine(Path.GetTempPath(), $"silence-{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(silence, Silence(16_000));
        try
        {
            var printed = new List<string>();
            var options = new VoiceOptions { WavPath = silence, LogPath = null, StartSlm = false, Act = false };
            var breaks = false;
            var engine = new VoiceEngine(options, new EngineHost { Files = new UserFiles(null), Print = line =>
            {
                if (Volatile.Read(ref breaks) && line.Contains('!')) throw new InvalidOperationException("the window is gone");
                printed.Add(line);
            } });
            await engine.StartAsync();
            Assert.Equal((EngineState.Ready, null), (engine.State, engine.Problem));
            await engine.Parts.Session.DrainAsync();
            // This host gave no console, so no window is off limits.
            Assert.Equal("nothing: this program has no console", engine.Parts.Session.GuardedConsole);
            Assert.DoesNotContain(printed, line => line.Contains("Never acted on", StringComparison.Ordinal));
            engine.SetActing(true);
            Assert.True(engine.Parts.Session.Options.Act);
            engine.SetLongerRequests(false);
            Assert.False(engine.Parts.Pipeline.Escalation.Enabled);

            // Nothing is said and nothing is being done, once the last piece of work has ended.
            Assert.True(await Becomes(() => !engine.IsBusy));
            var working = new TaskCompletionSource();
            engine.Parts.Session.Post(() => working.Task);
            Assert.True(engine.IsBusy);
            working.SetResult();
            Assert.True(await Becomes(() => !engine.IsBusy));

            // Something that goes wrong, also while that is being said, is not the end of listening.
            breaks = true;
            engine.Parts.Session.Post(() => throw new IOException("the log is open in another program"));
            var next = new TaskCompletionSource();
            engine.Parts.Session.Post(() => { next.SetResult(); return Task.CompletedTask; });
            await next.Task.WaitAsync(TimeSpan.FromSeconds(5));
            breaks = false;

            // Hands-free by the talk key's own switch, as a double tap does it.
            foreach (var on in (bool[])[false, true, false, true])
            {
                engine.Parts.Speech.Activation.SetHandsFree(on);
                Assert.True(await Becomes(() => engine.HandsFree == on));
            }

            // Pause is "go to sleep" and Resume is "wake up", also for the words that are listened for.
            Assert.Contains(engine.WhatCanISay(), g => g.Title == "Apps and windows");
            foreach (var pause in (bool[])[true, true, false, false])
            {
                var changed = new TaskCompletionSource();
                engine.Changed += () => changed.TrySetResult();
                var already = engine.Paused == pause;
                engine.SetPaused(pause);
                if (!already) await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(pause, engine.Paused);
                Assert.Equal(pause ? RouterMode.Sleep : RouterMode.Normal, engine.Parts.Pipeline.State.Mode);
                Assert.Equal(!pause, engine.WhatCanISay().Any(g => g.Title == "Apps and windows"));
            }
            Assert.Single(printed, line => line.Contains("asked to pause", StringComparison.Ordinal));

            await engine.DisposeAsync();
            Assert.Equal(["user files", "model client", "windows", "actions", "intent bus", "speech", "session", "model watch"], engine.Started.Started);
            Assert.Equal(Enumerable.Reverse(engine.Started.Started), engine.Started.Stopped);
            Assert.Throws<InvalidOperationException>(() => engine.Parts);
            Assert.DoesNotContain(printed, line => line.Contains("did not stop", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(silence);
        }
    }

    private static async Task<bool> Becomes(Func<bool> so)
    {
        for (var i = 0; !so() && i < 200; i++) await Task.Delay(20);
        return so();
    }

    /// <summary>A 16 kHz mono WAV file with nothing in it.</summary>
    private static byte[] Silence(int samples)
    {
        var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(16_000); w.Write(32_000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples * 2); w.Write(new byte[samples * 2]);
        return file.ToArray();
    }

    /// <summary>Skipped on a PC without the speech models.</summary>
    private sealed class WithSpeechModels : FactAttribute
    {
        public WithSpeechModels()
        {
            if (!File.Exists(Path.Combine(ModelsFolder.Resolve(null), "silero_vad.onnx"))) Skip = "The speech models are not in models/ (scripts/get-models.ps1).";
        }
    }
}
