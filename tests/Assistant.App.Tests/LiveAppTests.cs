using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.Tray;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>
/// Stage 3, step 2: one copy, the icon near the clock, hiding and quitting. The engine and Windows' own icon functions are
/// made up here, so no icon appears.
/// </summary>
public class LiveAppTests
{
    private static readonly string Name = AppInfo.Name;

    [Fact]
    public void Opening_it_again_tells_the_first_copy()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        using var opened = new AutoResetEvent(false);
        var first = OneCopy.First(name)!;
        first.Opened += () => opened.Set();
        for (var i = 0; i < 3; i++)
        {
            Assert.Null(OneCopy.First(name));
            Assert.True(opened.WaitOne(5000));
        }
        // While the first one stops, the next one is a copy of its own.
        first.Dispose();
        using var next = OneCopy.First(name);
        // An installed copy and one from the repository never run together: they want the same talk key. So the name is not the app's ID.
        Assert.Equal("Assistant.App", typeof(OneCopy).GetMethod(nameof(OneCopy.First))!.GetParameters()[0].DefaultValue);
        Assert.NotEqual("Assistant.App", AppInfo.Id);
        Assert.NotNull(next);
    }

    [Fact]
    public void The_engine_starts_once_the_window_is_there() => Live((app, voice, _, _) =>
    {
        Assert.Equal([], voice.Asked);
        app.Open();
        Until(() => voice.Asked.Count > 0);
        app.Window.Hide();
        app.Open();
        Stage.Wait();
        Assert.Equal(["start"], voice.Asked);
    });

    [Fact]
    public void Closing_the_window_hides_it_and_says_so_the_first_time() => Live((app, voice, windows, ended) =>
    {
        app.Open();
        for (var i = 0; i < 2; i++)
        {
            app.Window.Close();
            Assert.False(app.Window.IsVisible);
            // By the icon, and by opening the app again.
            if (i == 0) windows.Send(app, TrayIcon.Select);
            else app.Open();
            Assert.True(app.Window.IsVisible);
        }
        Assert.Equal([$"{Name} is still on. Open or quit it from its icon near the clock."], windows.Said);
        Assert.DoesNotContain("stop", voice.Asked);
        Assert.Empty(ended);
    });

    [Fact]
    public async Task The_window_opens_where_it_was_and_the_message_comes_once_for_ever()
    {
        var file = NoFile();
        var place = default(Rect);
        var first = SettingsFile.Open(file);
        Live((app, _, windows, _) =>
        {
            app.Open();
            (app.Window.Left, app.Window.Top, app.Window.Width, app.Window.Height) = (40, 30, 1000, 660);
            Stage.Wait();
            place = new Rect(app.Window.Left, app.Window.Top, app.Window.Width, app.Window.Height);
            app.Window.Close();
            Assert.Single(windows.Said);
        }, settings: first);
        await first.Saved;
        var second = SettingsFile.Open(file);
        Live((app, _, windows, _) =>
        {
            app.Open();
            Assert.Equal(place, new Rect(app.Window.Left, app.Window.Top, app.Window.Width, app.Window.Height));
            app.Window.WindowState = WindowState.Maximized;
            app.Quit();
            Assert.Empty(windows.Said);
        }, settings: second);
        await second.Saved;
        Assert.True(SettingsFile.Open(file).Start.Window is { IsMaximised: true });
        Live((app, _, _, _) =>
        {
            app.Open();
            Until(() => app.Window.WindowState == WindowState.Maximized);
            // And it still knows how large it was before that.
            Assert.Equal(place.Size, app.Window.RestoreBounds.Size);
        }, settings: SettingsFile.Open(file));
    }

    /// <summary>"Close this window" is a yes, and then Windows' own message to close it; "open voice control" brings it back.</summary>
    [Fact]
    public void By_voice_it_is_hidden_and_shown_again() => Live((app, voice, _, ended) =>
    {
        app.Open();
        const int close = 0x10;
        Hands.SendMessage(new WindowInteropHelper(app.Window).Handle, close, 0, 0);
        Until(() => !app.Window.IsVisible);
        Task.Run(voice.AskToOpen).Wait(); // from one of the engine's threads
        Until(() => app.Window.IsVisible);
        Assert.Empty(ended);
    });

    /// <summary>Krish closed the window, and the camera went on without a word (24 Dec 2026).</summary>
    [Fact]
    public void With_the_camera_on_closing_says_so_every_time() => Live((app, voice, windows, ended) =>
    {
        var still = $"{Name} is still on, and so is the camera. Quit it from its icon near the clock.";
        voice.Now = voice.Now with { State = VoiceState.Ready, Camera = true };
        for (var i = 1; i <= 3; i++)
        {
            app.Open();
            app.Window.Close();
            Assert.False(app.Window.IsVisible);
            Assert.Equal(Enumerable.Repeat(still, i), windows.Said);
        }
        // With the camera off as before: once, and that has been said now.
        voice.Now = voice.Now with { Camera = false };
        app.Open();
        app.Window.Close();
        Assert.Equal(3, windows.Said.Count);
        Assert.Empty(ended);
    });

    [Fact]
    public void The_icon_turns_the_camera_on_and_off_and_says_when_it_is_on() => Live((app, voice, windows, _) =>
    {
        voice.Now = voice.Now with { State = VoiceState.Ready };
        Until(() => windows.Tip == $"{Name}: listening");
        Assert.DoesNotContain(app.MenuNow, i => i.Words.Contains("camera", StringComparison.Ordinal)); // face and hands are off
        voice.Now = voice.Now with { Camera = true };
        Until(() => windows.Tip == $"{Name}: listening, camera on");
        app.MenuNow.Single(i => i.Words == "Turn the &camera off").Do();
        Assert.Equal(["turn the camera off"], voice.Asked.Where(a => a.Contains("camera", StringComparison.Ordinal)));
        voice.Now = voice.Now with { Camera = false, State = VoiceState.Paused };
        Until(() => windows.Tip == $"{Name}: paused");
        app.MenuNow.Single(i => i.Words == "Turn the &camera on").Do();
        Assert.Equal("turn the camera on", voice.Asked[^1]);
        // No two lines with the same letter to press.
        var letters = app.MenuNow.Select(i => char.ToLowerInvariant(i.Words[i.Words.IndexOf('&') + 1])).ToList();
        Assert.Equal(letters.Distinct(), letters);
    });

    /// <summary>"Quit voice control", and yes: what Quit in the icon's menu does, from one of the engine's threads and without a window.</summary>
    [Fact]
    public void By_voice_it_quits_as_from_the_menu()
    {
        List<string> Asked(Action<LiveApp, FakeVoice> quit)
        {
            List<string> asked = [];
            Live((app, voice, windows, ended) =>
            {
                app.Open();
                app.Window.Close();
                quit(app, voice);
                Until(() => ended.Count > 0);
                Assert.Equal([true], ended);
                Assert.False(windows.IsThere);
                Assert.False(app.Window.IsVisible);
                asked = [.. voice.Asked];
            });
            return asked;
        }
        var byVoice = Asked((_, voice) => Task.Run(voice.AskToQuit).Wait());
        Assert.Contains("stop", byVoice);
        Assert.Equal(Asked((app, _) => app.MenuNow.Single(i => i.Words == "&Quit").Do()), byVoice);
    }

    [Fact]
    public void A_minimised_window_comes_back_as_large_as_it_was() => Live((app, _, windows, _) =>
    {
        app.Open();
        app.Window.WindowState = WindowState.Maximized;
        app.Window.WindowState = WindowState.Minimized;
        windows.Send(app, TrayIcon.KeySelect);
        Until(() => app.Window.WindowState == WindowState.Maximized);
    });

    public static TheoryData<string, string, string> States => new()
    {
        { nameof(VoiceState.Starting), nameof(TrayState.Paused), "starting…" },
        { nameof(VoiceState.Ready), nameof(TrayState.Listening), "listening" },
        { nameof(VoiceState.CantHear), nameof(TrayState.Wrong), "it can’t hear you" },
        { nameof(VoiceState.Paused), nameof(TrayState.Paused), "paused" },
        { nameof(VoiceState.Failed), nameof(TrayState.Wrong), "it didn’t start" },
        { nameof(VoiceState.Broken), nameof(TrayState.Wrong), "it has stopped" },
    };

    [Theory]
    [MemberData(nameof(States))]
    public void The_icon_says_how_it_is_going(string state, string picture, string words) => Live((app, voice, windows, _) =>
    {
        voice.Now = voice.Now with { State = state == nameof(VoiceState.Ready) ? VoiceState.Paused : VoiceState.Ready };
        Stage.Wait();
        voice.Now = voice.Now with { State = Enum.Parse<VoiceState>(state) };
        Stage.Wait();
        Assert.Equal($"{Name}: {words}", windows.Tip);
        Assert.Equal(Pixels(Enum.Parse<TrayState>(picture), windows.Size), windows.Pixels);
    });

    [Fact]
    public void The_icon_follows_the_colours() => Live((_, _, windows, _) =>
    {
        var light = windows.Pixels;
        try
        {
            Wpf.App.Theme.Appearance = Appearance.Dark;
            Assert.NotEqual(light, windows.Pixels);
            Assert.Equal(Pixels(TrayState.Listening, windows.Size), windows.Pixels);
        }
        finally
        {
            Wpf.App.Theme.Appearance = Appearance.Light;
        }
        Assert.Equal(light, windows.Pixels);
    });

    [Fact]
    public void The_menu_opens_and_quits() => Live((app, voice, windows, ended) =>
    {
        windows.Choice = "&Open";
        windows.Send(app, TrayIcon.ContextMenu);
        Assert.True(app.Window.IsVisible);
        Assert.Equal(["&Open", "&Pause", "Show the &bar", "&Quit"], windows.Menu);
        windows.Choice = null; // Esc
        windows.Send(app, TrayIcon.ContextMenu);
        Assert.Empty(ended);
        windows.Choice = "&Quit";
        windows.Send(app, TrayIcon.ContextMenu);
        Until(() => ended.Count > 0);
        Assert.Equal([true], ended);
        Assert.Equal("stop", voice.Asked[^1]);
    });

    [Fact]
    public void The_menu_pauses_and_shows_the_bar() => Live((app, voice, windows, _) =>
    {
        foreach (var choice in (string[])["&Pause", "Show the &bar"]) Choose(choice);
        voice.Now = voice.Now with { State = VoiceState.Paused, IsPaused = true, IsBarShown = true };
        Stage.Wait();
        foreach (var choice in (string[])["&Resume", "Hide the &bar"]) Choose(choice);
        Assert.Equal(["pause", "show the bar", "resume", "hide the bar"], voice.Asked);

        // Without an engine there is nothing to pause.
        voice.Now = voice.Now with { State = VoiceState.Failed, IsPaused = false, IsBarShown = false };
        Stage.Wait();
        Choose("(nothing)");
        Assert.Equal(["&Pause", "Show the &bar"], windows.Off);

        void Choose(string words)
        {
            windows.Choice = words;
            windows.Send(app, TrayIcon.ContextMenu);
        }
    });

    [Fact]
    public void Quit_takes_everything_away_at_once_and_waits_for_the_engine()
    {
        var stopping = new TaskCompletionSource();
        Live((app, voice, windows, ended) =>
        {
            app.Open();
            var about = new Window { Owner = app.Window };
            about.Show();
            app.Quit();
            Assert.False(windows.IsThere);
            Assert.False(app.Window.IsVisible || about.IsVisible);
            Assert.Equal("stop", voice.Asked[^1]);
            app.Open(); // too late
            Stage.Wait();
            Assert.False(app.Window.IsVisible);
            Assert.Empty(ended);
            stopping.SetResult();
            Until(() => ended.Count > 0);
            app.Quit(); // twice
            Assert.Equal([true], ended);
        }, stopping.Task);
    }

    [Fact]
    public void Quit_ends_the_app_also_when_the_engine_does_not_stop() => Live((app, _, _, ended) =>
    {
        app.Quit();
        Until(() => ended.Count > 0);
        Assert.Equal([false], ended);
    }, new TaskCompletionSource().Task);

    /// <summary>Explorer may not be there yet, or start again.</summary>
    /// <summary>Step 7: Windows shuts down, or the user signs out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_Windows_ends_it_stops_and_does_not_wait_long(bool stops) => Live((app, voice, windows, _) =>
    {
        app.Open();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        app.OnWindowsEnds(app, null!);
        Assert.InRange(watch.ElapsedMilliseconds, stops ? 0 : 280, 3000);
        Assert.Equal("stop", voice.Asked[^1]);
        Assert.False(windows.IsThere || app.Window.IsVisible);
        app.OnWindowsEnds(app, null!); // once is enough
        Assert.Single(voice.Asked, "stop");
    }, stops ? null : new TaskCompletionSource().Task);

    [Fact]
    public void An_error_in_a_window_is_said_and_voice_goes_on()
    {
        var tell = LiveApp.Tell;
        var told = new List<string>();
        try
        {
            Live((app, voice, _, ended) =>
            {
                app.Open();
                LiveApp.Tell = words =>
                {
                    told.Add(words);
                    // While the message is open, the same thing goes wrong again.
                    if (told.Count == 1) Break("again");
                };
                Break("The list is empty.");
                Assert.Equal([$"Something went wrong in this window. {Name} is still on.{Environment.NewLine}{Environment.NewLine}The list is empty."], told);
                Assert.Equal(2, voice.Noted.Count);
                Assert.DoesNotContain("stop", voice.Asked);
                Assert.Empty(ended);
                Assert.True(app.Window.IsVisible);
                Break("Later.");
                Assert.Equal(2, told.Count);

                void Break(string why)
                {
                    app.Window.Dispatcher.BeginInvoke(new Action(() => throw new InvalidOperationException(why)));
                    Stage.Wait();
                }
            });
        }
        finally
        {
            LiveApp.Tell = tell;
        }
    }

    [Fact]
    public void Windows_says_when_the_PC_woke_up() => Wpf.Run(() =>
    {
        var woke = 0;
        using (var watch = new WakeWatch(() => woke++))
        {
            Hands.SendMessage(watch.Handle, WakeWatch.PowerChange, 0xA, 0); // the battery
            Hands.SendMessage(watch.Handle, WakeWatch.PowerChange, 4, 0); // it goes to sleep
            Assert.Equal(0, woke);
            Hands.SendMessage(watch.Handle, WakeWatch.PowerChange, WakeWatch.ResumeAutomatic, 0);
            Assert.Equal(1, woke);
        }
    });

#if DEBUG
    [Fact]
    public void Ctrl_Shift_L_shows_the_last_lines() => Live((app, voice, _, _) =>
    {
        app.Open();
        var show = Windows.Show;
        var opened = new List<Window>();
        try
        {
            Windows.Show = opened.Add;
            voice.Note("the first line");
            var key = app.Window.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(b => b is { Key: System.Windows.Input.Key.L, Modifiers: System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift });
            key.Command.Execute(null);
            Hands.InWindow(Assert.Single(opened), () =>
            {
                var lines = Assert.Single(Look.All<System.Windows.Controls.TextBox>(opened[0]));
                Assert.Equal("the first line", lines.Text);
                Assert.True(lines.IsReadOnly);
                voice.Note("the second line");
                Until(() => lines.Text.EndsWith("the second line", StringComparison.Ordinal));
                key.Command.Execute(null); // it is open already
            });
            Assert.Single(opened);
        }
        finally
        {
            Windows.Show = show;
        }
    });
#endif

    [Fact]
    public void The_icon_is_offered_again_until_windows_has_it()
    {
        using var windows = new FakeWindows { Refuses = true };
        Wpf.Run(() =>
        {
            using var icon = new TrayIcon(() => { }, () => []);
            icon.Show(TrayState.Listening, "listening");
            Assert.False(icon.IsThere);
            windows.Refuses = false;
            Hands.SendMessage(icon.Handle, RegisterWindowMessage("TaskbarCreated"), 0, 0);
            Assert.True(icon.IsThere && windows.IsThere);
            Assert.Equal("listening", windows.Tip);

            // Explorer has forgotten it, and says that it has started.
            windows.IsThere = false;
            Hands.SendMessage(icon.Handle, RegisterWindowMessage("TaskbarCreated"), 0, 0);
            Assert.True(windows.IsThere);

            // It has forgotten it, and nobody said so.
            windows.IsThere = false;
            icon.Show(TrayState.Paused, "paused");
            Assert.True(windows.IsThere);
            Assert.Equal("paused", windows.Tip);
        });
        Assert.False(windows.IsThere);
    }

    [Theory]
    [InlineData(ColorSet.Light)]
    [InlineData(ColorSet.Dark)]
    [InlineData(ColorSet.HighContrast)]
    public void The_three_pictures_differ_in_every_size(ColorSet set) => Wpf.Run(() =>
    {
        using var colors = new UseColors(set);
        foreach (var size in (int[])[16, 20, 24, 28, 32, 40, 48, 64])
        {
            var all = Enum.GetValues<TrayState>().Select(state => (Picture: TrayPicture.Draw(state, size), Pixels: Pixels(state, size))).ToList();
            Assert.All(all, p => Assert.Equal((size, size), (p.Picture.PixelWidth, p.Picture.PixelHeight)));
            // Round corners, and something in the middle.
            Assert.All(all, p => Assert.Equal(0, p.Pixels[3]));
            Assert.All(all, p => Assert.Equal(255, p.Pixels[(size / 2 * size + size / 2) * 4 + 3]));
            // Not only in colour: also where the sign is.
            var shapes = all.Select(p => string.Concat(p.Pixels.Chunk(4).Select(c => c.SequenceEqual(p.Pixels.Skip((size / 2 * size + 1) * 4).Take(4)) ? '.' : '#'))).ToList();
            Assert.Equal(3, shapes.Distinct().Count());
            foreach (var state in Enum.GetValues<TrayState>())
            {
                var icon = TrayPicture.Icon(state, size);
                Assert.NotEqual(0, icon);
                DestroyIcon(icon);
            }
        }
    });

    private static byte[] Pixels(TrayState state, int size) => Pixels(TrayPicture.Draw(state, size));

    private static byte[] Pixels(BitmapSource picture)
    {
        var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
        picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
        return pixels;
    }

    /// <summary>A file that is not there yet, and that nobody else uses.</summary>
    private static string NoFile() => Path.Combine(Directory.CreateTempSubdirectory("assistant-app-tests-").FullName, "settings.json");

    private static SetUpParts Parts() => new(new SetUpProgress(null), new OwnProfile(null, 1000), new NoWindowsUser(), () => new TaskCompletionSource<PcLook>().Task);

    private sealed class NoWindowsUser : IWindowsUser
    {
        public Task<string?> ConfirmAsync(nint window, string why) => throw new NotSupportedException();
    }

    /// <summary>Part B, step 1: at the first start set-up comes, once, and the app works without it, too.</summary>
    [Fact]
    public void Set_up_opens_first_and_can_be_closed_and_finished_later()
    {
        var parts = Parts();
        Live((app, voice, windows, _) =>
        {
            app.Open();
            Until(() => app.SetUp?.IsVisible == true);
            Assert.False(app.Window.IsVisible);
            Until(() => voice.Asked.Contains("start")); // its tests need the engine
            Assert.NotNull(voice.Practises); // and nothing that is said counts outside
            app.Open(); // opened again from the icon
            Assert.Single(System.Windows.Application.Current.Windows.OfType<SetUpWindow>(), w => w.IsVisible);
            app.SetUp!.Close();
            Assert.True(app.Window.IsVisible);
            Assert.Null(voice.Practises);
            Stage.Wait();
            var row = Look.All<SettingsRow>(app.Window).Single(r => r.Title == "Finish set-up");
            Assert.Equal((true, "You can finish this later"), (row.IsVisible, row.Help));
            Assert.Equal(["start"], voice.Asked);
            app.Open(); // not a second time by itself
            Assert.Null(app.SetUp);
            parts.Progress.Finish();
            Assert.False(row.IsVisible);
        }, setUp: parts);
        // The next start, and one where it was not to open.
        Live((app, voice, _, _) =>
        {
            app.Open();
            Assert.True(app.Window.IsVisible);
            Assert.Null(app.SetUp);
        }, setUp: parts);
        Live((app, voice, _, _) =>
        {
            app.Open();
            Assert.True(app.Window.IsVisible);
            Assert.Null(app.SetUp);
        }, setUp: Parts(), skips: true);
    }

    /// <summary>Part C, step 5: started by Windows.</summary>
    [Fact]
    public void In_the_background_it_listens_without_a_window() => Live((app, voice, _, _) =>
    {
        app.StartInBackground();
        Stage.Wait();
        Assert.Equal(["start"], voice.Asked);
        Assert.False(app.Window.IsVisible);
        Assert.Null(app.SetUp);
        app.Open(); // a click on the icon: and there set-up is, which was never finished
        Until(() => app.SetUp?.IsVisible == true);
        Assert.Equal(["start"], voice.Asked);
    }, setUp: Parts());

    /// <summary>Started by Windows nobody sees when it can be used: a message near the clock says so, once for each start.</summary>
    [Fact]
    public void Started_by_windows_it_says_once_when_it_is_ready()
    {
        Live((app, voice, windows, _) =>
        {
            voice.Now = voice.Now with { State = VoiceState.Starting };
            app.StartInBackground();
            Stage.Wait();
            Assert.Empty(windows.Said); // it is still starting
            voice.Now = voice.Now with { State = VoiceState.Ready };
            Until(() => windows.Said.Count == 1);
            Assert.Equal($"{Name} is ready. Hold Right Shift and say what you need.", windows.Said[0]);
            // Not again when it sleeps, wakes up or starts again.
            voice.Now = voice.Now with { State = VoiceState.Paused, IsPaused = true };
            voice.Now = voice.Now with { State = VoiceState.Starting, IsPaused = false };
            voice.Now = voice.Now with { State = VoiceState.Ready };
            Stage.Wait();
            Assert.Single(windows.Said);
        });
        // With the window open it can be seen there; and what goes wrong is on the icon.
        foreach (var state in (VoiceState[])[VoiceState.Ready, VoiceState.Failed])
            Live((app, voice, windows, _) =>
            {
                voice.Now = voice.Now with { State = VoiceState.Starting };
            app.StartInBackground();
                if (state == VoiceState.Ready) app.Open();
                voice.Now = voice.Now with { State = state };
                Stage.Wait();
                Assert.Empty(windows.Said);
            });
        Live((app, voice, windows, _) =>
        {
            app.Open();
            voice.Now = voice.Now with { State = VoiceState.Ready };
            Stage.Wait();
            Assert.Empty(windows.Said);
        });
    }

    /// <summary>Part B, step 2: signed out the main window is gone and it doesn't listen, until the password is there.</summary>
    [Fact]
    public async Task Signed_out_it_only_shows_the_sign_in()
    {
        var parts = Parts();
        Assert.Null(await parts.Profile.CreateAsync("Asha", "asha", "blue-kettle-7", stay: true));
        parts.Progress.Finish();
        Live((app, voice, _, _) =>
        {
            app.Open();
            Until(() => voice.Asked.Contains("start"));
            Stage.Wait();
            Assert.Contains(Look.All<System.Windows.Controls.TextBlock>(app.Window), t => t.Text.EndsWith(", Asha", StringComparison.Ordinal));
            Assert.Equal("Asha", app.Window.View.Shell.Profile!.Name);
            parts.Profile.SignOut();
            Until(() => app.SetUp?.IsVisible == true);
            Assert.False(app.Window.IsVisible);
            Assert.Equal(("set-up/02-sign-in", true), (app.SetUp!.View.SetUp.CurrentScreen, voice.Asked.Contains("pause")));
            // "Wake up", the icon's menu or a microphone that is back doesn't let anybody in.
            var pauses = voice.Asked.Count(a => a == "pause");
            voice.Now = voice.Now with { State = VoiceState.Paused, IsPaused = true };
            Stage.Wait();
            voice.Now = voice.Now with { State = VoiceState.Ready, IsPaused = false };
            Until(() => voice.Asked.Count(a => a == "pause") > pauses);
            // Closed, it is only away: the app is not open without the password.
            app.SetUp.Close();
            Assert.False(app.SetUp.IsVisible);
            Assert.NotNull(voice.Practises);
            app.Open();
            Assert.True(app.SetUp.IsVisible);
            Assert.False(app.Window.IsVisible);
            Stage.Wait();
            Look.All<System.Windows.Controls.PasswordBox>(app.SetUp).Single().Password = "blue-kettle-7";
            Hands.Click(Hands.Called(app.SetUp.View, "Sign in"));
            Until(() => app.Window.IsVisible);
            Until(() => voice.Asked.Contains("resume"));
            Assert.Null(app.SetUp);
            Assert.Null(voice.Practises);
        }, setUp: parts);
        // The next start asks first, and doesn't listen before. Started by Windows it only says so near the clock.
        parts.Profile.SignOut();
        Live((app, voice, windows, _) =>
        {
            voice.Now = voice.Now with { State = VoiceState.Starting };
            app.StartInBackground();
            Stage.Wait();
            Assert.DoesNotContain("start", voice.Asked);
            Assert.Equal($"{Name}: sign in to use it", windows.Tip);
            app.Open();
            Until(() => app.SetUp?.IsVisible == true);
            Stage.Wait();
            Assert.DoesNotContain("start", voice.Asked);
            Assert.False(app.Window.IsVisible);
        }, setUp: parts);
    }

    private static void Live(Action<LiveApp, FakeVoice, FakeWindows, List<bool>> check, Task? stopping = null, SettingsFile? settings = null, SetUpParts? setUp = null, bool skips = false)
    {
        using var windows = new FakeWindows();
        Wpf.Run(() =>
        {
            var voice = new FakeVoice(VoiceState.Ready) { Stopping = stopping ?? Task.CompletedTask, SetUp = setUp };
            var ended = new List<bool>();
            var app = new LiveApp(voice, new LiveSettings(settings ?? SettingsFile.Open(NoFile()), voice), null, ended.Add) { LongestStop = TimeSpan.FromMilliseconds(500), LongestStopWithWindows = TimeSpan.FromMilliseconds(300), SkipsSetUp = skips };
            try
            {
                check(app, voice, windows, ended);
            }
            finally
            {
                app.Quit();
                app.Window.Close();
            }
        });
    }

    // On the window's thread, which has to go on meanwhile.
    internal static void Until(Func<bool> done)
    {
        for (var until = Environment.TickCount64 + 5000; !done(); Thread.Sleep(5))
        {
            Assert.True(Environment.TickCount64 < until, "it did not happen within 5 s");
            Stage.Wait();
        }
    }

    /// <summary>Windows' side of the icon: what it shows, and what the user does with it.</summary>
    private sealed class FakeWindows : IDisposable
    {
        private readonly Func<int, TrayIcon.IconData, bool> _ask = TrayIcon.Ask;
        private readonly Func<nint, int, int, IReadOnlyList<TrayItem>, int> _menu = TrayIcon.ShowMenu;

        public FakeWindows()
        {
            TrayIcon.Ask = Asked;
            TrayIcon.ShowMenu = (_, x, y, items) =>
            {
                Assert.Equal((-5, 1700), (x, y)); // a second screen can be left of the first
                Menu = [.. items.Select(i => i.Words)];
                Off = [.. items.Where(i => !i.IsOn).Select(i => i.Words)];
                return Menu.IndexOf(Choice ?? "") + 1;
            };
        }

        public bool Refuses { get; set; }

        public bool IsThere { get; set; }

        public string Tip { get; private set; } = "";

        public List<string> Said { get; } = [];

        public List<string> Menu { get; private set; } = [];

        public List<string> Off { get; private set; } = [];

        public string? Choice { get; set; }

        public int Size { get; private set; }

        public byte[] Pixels { get; private set; } = [];

        /// <summary>What Windows sends when the user does something with the icon.</summary>
        public void Send(LiveApp app, int what)
        {
            var place = (nint)((1700 << 16) | (-5 & 0xFFFF));
            Hands.SendMessage(_window, TrayIcon.FromIcon, place, (1 << 16) | what);
        }

        private nint _window;

        private bool Asked(int what, TrayIcon.IconData data)
        {
            _window = data.Window;
            if (Refuses) return false;
            switch (what)
            {
                case TrayIcon.Insert when IsThere: return false; // as Windows does
                case TrayIcon.Insert:
                    IsThere = true;
                    break;
                case TrayIcon.Modify when !IsThere: return false;
                case TrayIcon.Delete:
                    IsThere = false;
                    break;
            }
            if (data.Info.Length > 0) Said.Add(data.Info);
            if (data.Icon == 0) return true;
            Tip = data.Tip;
            var picture = Imaging.CreateBitmapSourceFromHIcon(data.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            Size = picture.PixelWidth;
            Pixels = LiveAppTests.Pixels(new FormatConvertedBitmap(picture, System.Windows.Media.PixelFormats.Bgra32, null, 0));
            return true;
        }

        public void Dispose() => (TrayIcon.Ask, TrayIcon.ShowMenu) = (_ask, _menu);
    }

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);
}
