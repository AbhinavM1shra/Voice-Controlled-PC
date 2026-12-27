using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Assistant.App;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.Bar;
using Assistant.Voice;
using Assistant.Voice.Tests;

namespace Assistant.RealRun;

/// <summary>
/// The real app, with its bar, hearing voices of Windows, really clicking and typing in the test window (24 Dec 2026):
/// <c>Assistant.RealRun &lt;folder&gt; &lt;rows, such as abc&gt; &lt;times&gt;</c>. It ends at once when another window comes to the front or somebody uses the PC (exit code 3); what was tried
/// until then is in results.tsv in the folder. "watch" in place of the rows: with --no-act, to see the fence hold.
/// </summary>
internal static class Program
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static App.App _app = null!;

    /// <summary>What goes wrong before the first try is said here, and not in a message from Windows that waits for somebody to close it.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            return Go(args);
        }
        catch (Exception e)
        {
            Say($"FAILED: {e}");
            Environment.Exit(1);
            return 1;
        }
    }

    private static int Go(string[] args)
    {
        if (args is ["typing"])
            return Typing.GoAsync(Path.Combine(AppContext.BaseDirectory.Replace("Assistant.RealRun", "Assistant.TestWindow"), "Assistant.TestWindow.exe"), Say).GetAwaiter().GetResult();
        if (args is not [var place, var rows, var often, .. var more] || !int.TryParse(often, out var times))
        {
            Console.WriteLine("Assistant.RealRun <folder> <rows, such as abc> <times> [first number] [rounds]");
            return 2;
        }
        var folder = Directory.CreateDirectory(place).FullName;
        var user = OwnPlaces.Use(Path.Combine(folder, "user"));
        var ear = Path.Combine(folder, "ear");
        if (Directory.Exists(ear)) Directory.Delete(ear, recursive: true);
        Directory.CreateDirectory(ear);
        if (rows.Contains('g')) Change(@"(?m)^(\s+paste:) true", "$1 false", "paste: false");
        // It answers from the start; whether it is asked is what the row turns on and off.
        using var model = rows.Contains('l') ? new StandInModel(Run.Steps) : null;
        if (model is not null) Change(@"(?m)^(\s+openvino_endpoint:) \S+", $"$1 {model.Endpoint}", model.Endpoint);
        _app = new App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // No camera, no model server, no sounds; and always the same at the start.
        var start = new AppSettings
        {
            KnowsTheIcon = true, ShowsWords = rows.IndexOfAny(['h', 'i']) >= 0, MarksUnsure = rows.Contains('i'),
            Voice = new VoiceSettings { HandsFree = true, LongerRequests = false, FaceAndHands = false, ClickThis = true, IgnoreOthers = false, Sounds = false, IsBarShown = true, LearnCorrections = false },
        };
        Directory.CreateDirectory(user);
        File.Delete(Path.Combine(user, SettingsFile.Name));
        var file = SettingsFile.Open(Path.Combine(user, SettingsFile.Name));
        file.Save(start);
        file.Saved.Wait();
        file = SettingsFile.Open(Path.Combine(user, SettingsFile.Name));
        _app.Load(Theme.Appearance.Light);
        var bar = new OwnBar(file.Start);
        var voice = RealVoice.Create(file.Start.Voice, act: rows != "watch", startModelServer: false, user, file.Location, ear, bar: bar, playNew: true, onlyIn: TheWindow.Process);
        var live = new LiveApp(voice, new LiveSettings(file, voice), null, _ => _app.Shutdown()) { SkipsSetUp = true };
        var code = 1;
        var program = Path.Combine(AppContext.BaseDirectory.Replace("Assistant.RealRun", "Assistant.TestWindow"), "Assistant.TestWindow.exe");
        using var window = new TheWindow(program);
        using var hands = new Hands(window);
        live.StartInBackground();
        var tries = Task.Run(async () =>
        {
            var run = new Run(voice, bar, window, hands, new Voices(Path.Combine(folder, "..", "clips"), ear), Path.Combine(folder, "results.tsv"), Say) { Other = rows.Contains('x') ? AnotherName(program) : null, Shots = Directory.CreateDirectory(Path.Combine(folder, "shots")).FullName, Settings = file.Start.Voice };
            try
            {
                await run.StartAsync();
                var from = more is [var first, ..] && int.TryParse(first, out var at) ? at : 1;
                IEnumerable<string> all = rows == "watch" ? ["watch"] : rows.Select(r => $"{r}");
                // "rounds": each row once, and then all again, so that each has had its turn when it has to stop.
                foreach (var (row, i) in more.Contains("rounds") ? Enumerable.Range(from, times).SelectMany(i => all.Select(row => (row, i))) : all.SelectMany(row => Enumerable.Range(from, times).Select(i => (row, i))))
                    await run.TryAsync(row, i);
                code = 0;
            }
            catch (Stopped e)
            {
                Say($"STOPPED: {e.Message}");
                code = 3;
            }
            catch (Exception e)
            {
                Say($"FAILED: {e}");
            }
            File.WriteAllLines(Path.Combine(folder, "lines.txt"), voice.Lines);
            if (voice.WhyStopped is null) _ = _app.Dispatcher.BeginInvoke(live.Quit);
        });
        _app.Run();
        // When the fence has ended the app, what was tried is still written down.
        tries.Wait(TimeSpan.FromSeconds(20));
        Say($"the end, code {code}");
        window.Dispose();
        Environment.Exit(code);
        return code;
    }

    private static void Say(string text)
    {
        lock (Clock) Console.WriteLine($"{Clock.Elapsed.TotalSeconds,6:0.0}  {text}");
    }

    /// <summary>
    /// Another setting in the copy of understand.yaml that belongs to this program, until it ends. Row g: longer text is pasted, so that there is nothing to
    /// stop, and here it is typed key by key, as when the clipboard can't be used. Row l: where the language model is.
    /// </summary>
    private static void Change(string setting, string to, string isSoAlready)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "data", "understand.yaml");
        var text = File.ReadAllText(file);
        var changed = System.Text.RegularExpressions.Regex.Replace(text, setting, to);
        if (changed == text && !text.Contains(isSoAlready)) throw new InvalidOperationException($"understand.yaml has no {setting}.");
        File.WriteAllText(file, changed);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.WriteAllText(file, text);
    }

    /// <summary>The test window again, as a program with another name: for the fence it is a stranger.</summary>
    private static string AnotherName(string program)
    {
        var other = program.Replace("Assistant.TestWindow.exe", "Assistant.OtherWindow.exe");
        File.Copy(program, other, overwrite: true);
        return other;
    }

    internal static T Hidden<T>(object of, string name) => (T)of.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(of)!;
}

/// <summary>The run can't go on: another window, a person, or a locked screen.</summary>
internal sealed class Stopped(string why) : Exception(why);
