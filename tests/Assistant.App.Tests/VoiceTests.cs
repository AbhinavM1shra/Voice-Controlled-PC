using System.Diagnostics;
using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Pretend;
using Assistant.App.Screens;
using Assistant.App.ViewModels;
using Assistant.Bar;
using Assistant.Voice;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Stage 3, step 1: Home says how voice control is doing, and the app's side of the engine. The engine's parts are made up here.</summary>
public class VoiceTests
{
    private const string Engine = "The engine's own words.";

    public static TheoryData<string, string, string, string> States => new()
    {
        { nameof(VoiceState.Starting), "", "Starting…", "This takes a few seconds." },
        { nameof(VoiceState.Ready), "", "Everything’s working", "Hold F9 and say what you need." },
        { nameof(VoiceState.CantHear), Engine, "It can’t hear you", Engine },
        // Without hands-free nothing is heard until the key is held.
        { nameof(VoiceState.Paused), "", "Paused", "Hold F9 and say “wake up”, or press Resume." },
        { nameof(VoiceState.Failed), Engine, "Voice control didn’t start", Engine },
        { nameof(VoiceState.Broken), Engine, "Voice control has stopped", Engine },
    };

    /// <summary>28 Dec 2026: "Everything’s working" stood above "The bar has stopped working".</summary>
    [Fact]
    public void Home_does_not_say_that_everything_works_when_the_bar_has_failed() => Wpf.Run(() =>
    {
        const string All = "Everything’s working", NotTheBar = "Voice control works, but the bar doesn’t";
        var voice = new FakeVoice(VoiceState.Ready);
        voice.Now = voice.Now with { IsBarShown = true };
        using var stage = Home(voice);
        Assert.Equal((true, false), Says());
        Now(voice.Now with { IsBarShown = false, HasBarFailed = true });
        Assert.Equal((false, true), Says());
        // The bar is back. And one that the user has hidden works.
        Now(voice.Now with { IsBarShown = true, HasBarFailed = false });
        Assert.Equal((true, false), Says());
        Now(voice.Now with { IsBarShown = false });
        Assert.Equal((true, false), Says());
        // The microphone is gone as well.
        Now(voice.Now with { State = VoiceState.CantHear, HasBarFailed = true });
        Assert.Equal((false, false), Says());

        (bool, bool) Says() => (Texts().Contains(All), Texts().Contains(NotTheBar));

        List<string> Texts() => [.. Look.All<TextBlock>(stage.View).Where(t => t.IsVisible).Select(t => t.Text)];

        void Now(VoiceNow now)
        {
            voice.Now = now;
            Stage.Wait();
        }
    });

    /// <summary>Also when a double tap of the talk key turned it on.</summary>
    [Fact]
    public void Home_does_not_ask_for_the_talk_key_when_it_listens_without() => Wpf.Run(() =>
    {
        var voice = new FakeVoice(VoiceState.Ready);
        using var stage = Home(voice);
        foreach (var (on, text) in ((bool, string)[])[(true, "Just say what you need. You don’t have to hold Right Shift."), (false, "Hold Right Shift and say what you need.")])
        {
            voice.Now = voice.Now with { HandsFree = on };
            Stage.Wait();
            Assert.Contains(text, Look.All<TextBlock>(stage.View).Select(t => t.Text));
        }
    });

    [Theory]
    [MemberData(nameof(States))]
    public void Home_says_how_it_is_going(string state, string words, string title, string text) => Wpf.Run(() =>
    {
        // It was something else before, and the news comes from another thread.
        var voice = new FakeVoice(state == nameof(VoiceState.Starting) ? VoiceState.Ready : VoiceState.Starting);
        using var stage = Home(voice);
        Task.Run(() => voice.Now = new VoiceNow(Enum.Parse<VoiceState>(state), "F9", words)).Wait();
        Stage.Wait();
        stage.View.UpdateLayout();

        var texts = Look.All<TextBlock>(stage.View).Select(t => t.Text).ToList();
        Assert.Contains(title, texts);
        Assert.Contains(text, texts);
        var failed = state is nameof(VoiceState.Failed) or nameof(VoiceState.Broken);
        Assert.Equal(failed ? ["Try again"] : ["Practise again", "Check again"], Look.All<Button>(stage.View).Select(b => b.Content as string).Where(c => c?.EndsWith(" again", StringComparison.Ordinal) == true));
        if (failed) Click(Called(stage.View, "Try again"));
        Assert.Equal(failed ? ["try again"] : [], voice.Asked);
    });

    [Fact]
    public void The_pause_button_does_the_other_one_of_the_two() => Wpf.Run(() =>
    {
        var voice = new FakeVoice();
        using var stage = Home(voice);
        Assert.False(Named("Pause").IsEnabled); // it still starts
        voice.Now = voice.Now with { State = VoiceState.Ready };
        Stage.Wait();
        Click(Named("Pause"));
        Assert.Same(stage.View.FindResource("Icon.Pause"), Theme.Ui.GetIcon(Named("Pause")));

        // By voice or by the button: it is the engine that says so.
        voice.Now = voice.Now with { State = VoiceState.Paused, IsPaused = true };
        Stage.Wait();
        Assert.Same(stage.View.FindResource("Icon.Play"), Theme.Ui.GetIcon(Named("Resume")));
        Click(Named("Resume"));
        Assert.Equal(["pause", "resume"], voice.Asked);

        voice.Now = voice.Now with { State = VoiceState.Failed, IsPaused = false };
        Stage.Wait();
        Assert.False(Named("Pause").IsEnabled);

        Button Named(string name) => Look.All<Button>(stage.View).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
    });

    [Fact]
    public void The_help_button_lists_what_can_be_said() => Wpf.Run(() =>
    {
        var show = Windows.ShowOnTop;
        DialogWindow? opened = null;
        try
        {
            Windows.ShowOnTop = window => opened = (DialogWindow)window;
            using var stage = Home(new FakeVoice(VoiceState.Ready));
            Click(Look.All<Button>(stage.View).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Help with commands"));
        }
        finally
        {
            Windows.ShowOnTop = show;
        }
        using var errors = new WpfErrors();
        InWindow(opened!, () =>
        {
            Assert.Equal(["What you can say", "Apps", "open <app>", "close window", "It asks first", "Tips", "stop", "Stops what is running"],
                Look.All<TextBlock>(((DialogView)opened!.Content).Inside!).Select(t => t.Text).Where(t => t.Length > 0));
            errors.AssertNone();
        });
    });

    [Fact]
    public void A_screen_reader_hears_when_the_start_is_over() => Wpf.Run(() =>
    {
        var said = new List<string>();
        var say = Theme.Announce.Say;
        Theme.Announce.Say = (_, words) => said.Add(words);
        try
        {
            var voice = new FakeVoice();
            using var stage = Home(voice);
            voice.Now = voice.Now with { State = VoiceState.Ready };
            Stage.Wait();
            voice.Now = voice.Now with { State = VoiceState.Paused }; // the bar says this one
            Stage.Wait();
            Assert.Equal(["Everything’s working. Hold Right Shift and say what you need."], said);
        }
        finally
        {
            Theme.Announce.Say = say;
        }
    });

    [Fact]
    public async Task The_engine_starts_and_tells_how_it_went()
    {
        VoiceEngine? engine = null;
        var voice = new RealVoice((_, print) => engine = Made(print, _ => Task.CompletedTask), new VoiceSettings());
        Assert.Equal(new VoiceNow(VoiceState.Starting, "Right Shift"), voice.Now);
        var seen = new List<VoiceState>();
        voice.Changed += () => seen.Add(voice.Now.State);

        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        engine!.OnMode(Contracts.Mode.Sleep);
        Assert.Equal((VoiceState.Paused, true), (voice.Now.State, voice.Now.IsPaused));
        // It can't be woken by voice without a microphone, so that is what the user has to know.
        engine.OnMicrophone(new EngineProblem(EngineProblemKind.NoMicrophone, "No microphone found."));
        Assert.Equal((VoiceState.CantHear, "No microphone found."), (voice.Now.State, voice.Now.Words));
        Assert.True(voice.Now.IsPaused); // so the button still says Resume
        engine.OnMicrophone(null);
        engine.OnMode(Contracts.Mode.Command);
        Assert.Equal(new VoiceNow(VoiceState.Ready, "Right Shift"), voice.Now);

        await voice.StopAsync();
        Assert.Equal(EngineState.Stopped, engine.State);
        // What happens while it stops is no news.
        Assert.Equal([VoiceState.Ready, VoiceState.Paused, VoiceState.CantHear, VoiceState.Paused, VoiceState.Ready], seen);
    }

    [Fact]
    public async Task Try_again_starts_a_new_engine()
    {
        var engines = new List<VoiceEngine>();
        var voice = new RealVoice((_, print) =>
        {
            var works = engines.Count > 0;
            engines.Add(Made(print, _ => works ? Task.CompletedTask : throw new InvalidOperationException("The disk is full.")));
            return engines[^1];
        }, new VoiceSettings());
        voice.TryAgain(); // nothing has failed yet
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Failed);
        Assert.Equal("Voice control did not start. The disk is full.", voice.Now.Words);
        Assert.Single(engines);

        voice.TryAgain();
        voice.TryAgain(); // pressed twice
        await Until(() => voice.Now.State == VoiceState.Ready);
        Assert.Equal("", voice.Now.Words);
        await voice.StopAsync();
        Assert.Equal([EngineState.Failed, EngineState.Stopped], engines.Select(e => e.State));
    }

    /// <summary>Step 7: what nothing in the engine has caught.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_error_while_it_runs_is_said_and_a_new_engine_helps(bool whileItStarts)
    {
        var engines = new List<VoiceEngine>();
        var goOn = new TaskCompletionSource();
        var voice = new RealVoice((_, print) =>
        {
            engines.Add(Made(print, _ => goOn.Task));
            return engines[^1];
        }, new VoiceSettings());
        voice.Start();
        await Until(() => engines[0].State == EngineState.Starting);
        if (!whileItStarts)
        {
            goOn.SetResult();
            await Until(() => voice.Now.State == VoiceState.Ready);
        }
        voice.OnError(new InvalidOperationException("The disk is full."));
        if (whileItStarts) goOn.SetResult();
        await Until(() => voice.Now.State == VoiceState.Broken);
        Assert.Equal("There was an error. The disk is full.", voice.Now.Words);
        Assert.False(voice.Now.IsRunning);
        // All of it is stopped, so that the talk key and the microphone are free.
        await Until(() => engines[0].State == EngineState.Stopped);
        Assert.Equal(VoiceState.Broken, voice.Now.State);
        Assert.Contains(voice.Lines, l => l.Contains("InvalidOperationException", StringComparison.Ordinal));

        voice.TryAgain();
        await Until(() => voice.Now.State == VoiceState.Ready);
        Assert.Equal((2, ""), (engines.Count, voice.Now.Words));
        await voice.StopAsync();
        voice.OnError(new InvalidOperationException("Too late.")); // no news any more
        Assert.Equal(VoiceState.Ready, voice.Now.State);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("the microphone", 2)]
    public async Task After_sleep_it_starts_again_only_when_a_part_does_not_answer(string silent, int expected)
    {
        var engines = new List<VoiceEngine>();
        var checks = 0;
        var checking = new TaskCompletionSource();
        var voice = new RealVoice((_, print) =>
        {
            engines.Add(Made(print, _ => Task.CompletedTask));
            return engines[^1];
        }, new VoiceSettings())
        {
            AfterSleep = TimeSpan.FromMilliseconds(20),
            IsBusy = _ => false,
            Check = async _ =>
            {
                checks++;
                await checking.Task;
                return silent.Length == 0 ? [] : [silent];
            },
        };
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        voice.WokeUp();
        voice.WokeUp(); // Windows says it twice
        await Until(() => checks > 0);
        checking.SetResult();
        await Until(() => engines.Count == expected && voice.Now is { State: VoiceState.Ready, IsRestarting: false });
        await Task.Delay(100);
        Assert.Equal((1, expected), (checks, engines.Count));
        Assert.Null(voice.Now.WentBack); // the settings are the same as before

        // The next time the PC sleeps it is checked again.
        await Until(() =>
        {
            voice.WokeUp();
            return checks > 1;
        });
        await voice.StopAsync();
    }

    /// <summary>"It goes on when the headset is connected" was forgotten when voice control started again meanwhile, and then it never went on.</summary>
    [Fact]
    public async Task Waiting_for_a_microphone_lasts_over_a_new_start()
    {
        var engines = new List<VoiceEngine>();
        await using var bar = new OwnBar(new Saved.AppSettings());
        var voice = new RealVoice((_, print) =>
        {
            engines.Add(Made(print, _ => Task.CompletedTask));
            return engines[^1];
        }, new VoiceSettings { Microphone = new MicrophoneChoice("{7}", "Headset") })
        {
            Bar = bar,
            AfterSleep = TimeSpan.FromMilliseconds(20),
            IsBusy = _ => false,
            Check = _ => Task.FromResult<IReadOnlyList<string>>(["the microphone"]),
        };
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        voice.OnBarPressed(BarAct.WaitForMicrophone);
        engines[0].OnMode(Contracts.Mode.Sleep);
        Assert.Equal("Headset", WaitsFor());
        voice.WokeUp();
        await Until(() => engines.Count == 2 && voice.Now is { State: VoiceState.Ready or VoiceState.Paused, IsRestarting: false });
        Assert.Equal("Headset", WaitsFor());
        // Only when the user wakes it up, it doesn't wait any more.
        engines[1].OnMode(Contracts.Mode.Sleep);
        Assert.Equal("Headset", WaitsFor());
        engines[1].OnMode(Contracts.Mode.Command);
        await Until(() => WaitsFor().Length == 0);
        await voice.StopAsync();

        string WaitsFor()
        {
            var waits = "";
            bar.Change(w =>
            {
                waits = w.WaitsFor;
                return w;
            });
            return waits;
        }
    }

    [Fact]
    public async Task What_broke_while_the_PC_slept_starts_again_by_itself()
    {
        var engines = new List<VoiceEngine>();
        var voice = new RealVoice((_, print) =>
        {
            engines.Add(Made(print, _ => Task.CompletedTask));
            return engines[^1];
        }, new VoiceSettings()) { AfterSleep = TimeSpan.FromMilliseconds(20) };
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Ready);
        voice.OnError(new InvalidOperationException("The device was removed."));
        await Until(() => voice.Now.State == VoiceState.Broken);
        voice.WokeUp();
        await Until(() => voice.Now.State == VoiceState.Ready);
        Assert.Equal(2, engines.Count);
        await voice.StopAsync();
    }

    [Fact]
    public async Task Stopping_ends_a_start_that_takes_long()
    {
        VoiceEngine? engine = null;
        var voice = new RealVoice((_, print) => engine = Made(print, stop => Task.Delay(Timeout.Infinite, stop)), new VoiceSettings());
        voice.Start();
        await Until(() => engine!.State == EngineState.Starting);
        await voice.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(EngineState.Stopped, engine!.State);
        voice.Start();
        await voice.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(EngineState.Stopped, engine.State);
    }

    [Fact]
    public async Task It_does_not_start_next_to_the_console_and_can_try_again()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        using var console = new EngineTurn(EngineProgram.Console, name);
        Assert.True(console.Take());
        var voice = new RealVoice((_, print) => Made(print, _ => Task.CompletedTask), new VoiceSettings(), new EngineTurn(EngineProgram.App, name));
        Assert.StartsWith("The voice console is running.", voice.WhyNot);
        voice.Start();
        await Until(() => voice.Now.State == VoiceState.Failed);
        Assert.Equal(voice.WhyNot, voice.Now.Words);

        console.Dispose();
        voice.TryAgain();
        await Until(() => voice.Now.State == VoiceState.Ready);
        Assert.False(console.Take()); // now it is the console that has to wait
        await voice.StopAsync();
        Assert.True(console.Take());
    }

    [Fact]
    public async Task It_waits_for_the_copy_before_it_to_stop()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        var before = new EngineTurn(EngineProgram.App, name);
        Assert.True(before.Take());
        var voice = new RealVoice((_, print) => Made(print, _ => Task.CompletedTask), new VoiceSettings(), new EngineTurn(EngineProgram.App, name));
        Assert.Null(voice.WhyNot);
        voice.Start();
        await Task.Delay(300);
        Assert.Equal(VoiceState.Starting, voice.Now.State);
        before.Dispose();
        await Until(() => voice.Now.State == VoiceState.Ready);
        await voice.StopAsync();
    }

    /// <summary>Rule 5: a window never waits, whatever the engine is busy with.</summary>
    [Fact]
    public async Task Nothing_asked_of_the_engine_makes_the_caller_wait()
    {
        const int Soon = 3000; // the engine is busy for ever, so this only leaves room for a slow PC
        // The first use loads the engine's files. Just after a build Windows looks through them, which can take 4 s.
        var first = new RealVoice((_, print) => Made(print, _ => Task.CompletedTask), new VoiceSettings());
        first.Start();
        await Until(() => first.Now.State == VoiceState.Ready);
        Ask(first);
        await first.StopAsync();

        using var busy = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var voice = new RealVoice((_, print) => Made(print, _ =>
        {
            started.Set();
            busy.Wait();
            return Task.CompletedTask;
        }), new VoiceSettings());
        var watch = Stopwatch.StartNew();
        voice.Start();
        Assert.True(watch.ElapsedMilliseconds < Soon, $"{watch.ElapsedMilliseconds} ms");
        Assert.True(started.Wait(5000));
        watch.Restart();
        Ask(voice);
        var stopping = voice.StopAsync();
        Assert.True(watch.ElapsedMilliseconds < Soon, $"{watch.ElapsedMilliseconds} ms");
        Assert.False(stopping.IsCompleted);
        busy.Set();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));

        static void Ask(RealVoice voice)
        {
            voice.TryAgain();
            voice.Pause(true);
            voice.ShowBar(true);
            voice.Use(new VoiceSettings(IgnoreOthers: false));
            Assert.Empty(voice.WhatCanISay());
            _ = voice.Now;
        }
    }

    /// <summary>Rule 4: spoken words are in what it prints.</summary>
    [Fact]
    public void Only_the_last_500_lines_are_kept()
    {
        Action<string>? print = null;
        var voice = new RealVoice((_, p) => Made(print = p, _ => Task.CompletedTask), new VoiceSettings());
        for (var i = 1; i <= 750; i++) print!($"line {i}");
        Assert.Equal(500, voice.Lines.Count);
        Assert.Equal(("line 251", "line 750"), (voice.Lines[0], voice.Lines[^1]));
    }

    /// <summary>An engine without its parts: no microphone, no models and no bar.</summary>
    internal static VoiceEngine Made(Action<string> print, Func<CancellationToken, Task> start) =>
        new(new VoiceOptions { LogPath = null, StartSlm = false }, new EngineHost { Print = print }, async (_, _, stop) =>
        {
            await start(stop);
            return null;
        });

    private static Stage Home(IVoice voice) => new(new MainView(MainView.Home, new PretendApp(), voice), 1280, 800);

    internal static async Task Until(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done(); await Task.Delay(5))
            Assert.True(watch.ElapsedMilliseconds < 5000, "it did not happen within 5 s");
    }
}
