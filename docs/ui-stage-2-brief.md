# Brief for Claude Code: new UI, stage 2 (the engine works without the console)

Written 23 Dec 2026, from the code on `ui-stage-1` at b5d9808. Stage 1 (the look) is done.

## Goal

Today `src/Assistant.Voice/Program.cs` (600 lines) starts everything: speech, planner, actions, gestures and the bar. Only
a console can do that. Move this into a library, `Assistant.Engine`, that any program can start and stop. The console then
uses it and behaves **exactly as before**. In stage 3 the new app will use the same engine.

This stage has no new features and nothing new to see. It is the riskiest change in the plan, so it is done alone.

## Rules

1. **Nothing changes for the user of the console:** the same flags, typed commands, printed lines, log files, folders and
   bar. The only addition is the typed command `restart` (step 6).
2. Do not edit the `VoicePc.*` projects or `external/`. If you need something from them, write it in
   `docs/requests-for-voicepc.md` and work around it.
3. Do not touch `Assistant.App` or `Assistant.Theme`. The app stays pretend in this stage.
4. **Whenever you run the console yourself, use `--no-act`,** so that it can't click or type on this PC. Do not use
   `--gesture`: Krish tests the camera. Do not run the `desktop` and `goals` benches.
5. Output that holds spoken words (console output, `--json`, replay files) goes only in `logs/engine-stage-2/`, which git
   ignores. Never commit it. Leave `demo/output` and `tools/slm-dataset` alone, and add files to commits by name.
6. No new NuGet packages, and no clean-up on the way. If you see something worth fixing, put it in the report.
7. After each step: build, all tests green, commit on the branch `ui-stage-2`, and a five-line report. Do not push.

## Step 1: write down how it works today

Before changing anything, so that there is something to compare with:

- All tests: the count for each project.
- `--help` text (an unknown flag prints it), `--apps`, and `--slm`.
- `--wav` with `--no-act --json --no-slm-start` on at least 20 clips from `recordings/`, commands and dictation. Stop any
  model server first and keep an empty Notepad in front, so that every run sees the same thing.
- `--replay-text` and `--replay-audio` on what is there.
- A normal start with `--no-act`: every line until it is ready, then `help`, `apps word`, `slm`, `cache`, `history`,
  `vocabulary`, `chat`, `json on`, `json off`, `hands-free on`, `hands-free off`, `act off`, `screen`, `quit`.
- Start time until ready, and memory when ready.

Write a small script that compares two such folders and ignores times, ids and process numbers. Run the same thing twice
today to learn what differs by itself.

## Step 2: move the files

- New project `src/Assistant.Engine`, a library with the same target framework and settings as `Assistant.Voice`.
- Move everything from `Assistant.Voice` except `Program.cs`, with `git mv`. **Keep the namespace `Assistant.Voice`** and
  change nothing inside the files. This commit is a pure move, so git can follow the files when Abhinav's work is merged.
- `Assistant.Voice` keeps `Program.cs` and references the engine. The script `ovms-gpu.ps1` and the `data` folder must still
  end up next to the exe.
- `Assistant.Bench.csproj` borrows `..\Assistant.Voice\AppIndex.cs`. Point it to the new place. Also check the solution file,
  `InternalsVisibleTo`, `tools/` and the README for the old paths.

## Step 3: the engine class

```csharp
public sealed class VoiceEngine : IAsyncDisposable
{
    public VoiceEngine(VoiceOptions options, EngineHost host);
    public Task StartAsync(CancellationToken stop = default);   // returns when it is listening
    public EngineState State { get; }                           // NotStarted, Starting, Ready, Stopping, Stopped, Failed
    public EngineProblem? Problem { get; }                      // why it failed, in plain words, and what kind
    public event Action? Changed;                               // the state changed; raised on any thread
    public event Action? BarClosed;                             // the host decides what that means
    public void SetHandsFree(bool on);
    public void SetActing(bool on);
    public void SetLongerRequests(bool on);
}

public sealed record EngineHost
{
    public required Action<string> Print { get; init; }         // every line that goes to the console today
    public OwnConsole.Snapshot? Console { get; init; }          // null: there is no console
}
```

The names may change if you find better ones; the split may not. Notes:

- An engine starts once. To start again, make a new one.
- **Keep the order of the start.** Many comments in `Program.cs` say why something comes before something else. Move those
  comments along.
- **Keep the order of the stop:** the reverse of the start, as `using` does today. A pinch that still holds the mouse button
  lets go first. The model cache log takes its last look before the model server stops.
- **A start that fails half-way** stops everything it had already started. Missing models, a broken YAML file and no
  microphone each give a clear `Problem`.
- `StartAsync` can be cancelled while the models load.
- What the console's typed commands need beyond this can be `internal`, open only to `Assistant.Voice` and the tests.

## Step 4: the console uses it

`Program.cs` keeps only what belongs to a console: the DPI call and `OwnConsole.Capture()` as its first lines, the flags and
help text, the checks that end by themselves (`--apps`, `--slm`, `--replay-text`, `--replay-audio`), the typed commands, and
what is printed. `--wav` runs on the engine. When the bar is closed, the console ends, as today.

## Step 5: no console needed

- No `Console.` anywhere in `Assistant.Engine`. Everything goes through `EngineHost.Print`. A test checks this.
- **The engine's own windows.** Without a console, `OwnConsole` must guard nothing. Today `VoiceSession` calls
  `OwnConsole.Capture()` when it gets no snapshot, and `Resolve` then takes the first parent program with a window. For an app
  opened from the Start menu or a folder that is Explorer, so no command would work in any folder window. Add a test for
  this.
- The app's own windows are stage 3. Do not solve that here.

## Step 6: stop and start again in the same program

The app will need this when a setting changes that is only read at the start, such as the talk key. Nothing in the code does it today.

- Add the typed command `restart`: it stops the engine, makes a new one with the same options and starts it.
- Run it 5 times in a row with `--no-act`. After each: it listens again, the talk key and hands-free work, there is one bar,
  one keyboard hook and one model server, and port 8000 is not left busy.
- Write down memory after each. It may not climb each time. If the speech model or something else is not let go, find out
  what. If the cause is in `VoicePc.*`, report it.
- Look for things that are made once per program and shared (`static`): log names, hotkeys, hooks, caches.
- Automatic tests for what can be tested without a microphone: the order of start and stop, a failed start, a cancelled
  start, and stopping twice.

## Step 7: Windows' regional settings

`Directory.Build.props` turns regional settings off for every program. The new app must have them on, or WPF crashes on our
fonts. So the engine will run with them on for the first time.

- Run all tests once with `-p:InvariantGlobalization=false` and the current culture set to German (a comma in decimals), and
  once with Hindi (India). Then do the `--wav` comparison from step 1 the same way.
- Fix what breaks in our own projects by naming the invariant culture where the code reads or writes numbers, dates or
  words. List what breaks in `VoicePc.*` in `docs/requests-for-voicepc.md`.
- Keep the switch as it is for the console. Leave behind a test that would catch this again.

## Step 8: compare and report

- Repeat all of step 1 and compare. Every difference is explained or fixed.
- README: where the engine is, how a program starts it (about 10 lines), and `restart`.
- Final report: tests before and after, the comparison, start time and memory before and after, memory over 5 restarts,
  what you could not check, and the list for Krish below with anything you want to add.

## What Krish tests by hand (about 10 minutes)

Start it with `powershell -ExecutionPolicy Bypass -File scripts\run.ps1`, then:

1. Hold Right Shift: "open notepad".
2. Dictate a sentence with a number in it: "The total is one thousand five hundred rupees."
3. "Show numbers", then say one of them.
4. Tap Right Shift twice for hands-free, say a command, tap twice again.
5. "Close this window", then answer "no".
6. A longer request: "Open settings and go to Bluetooth."
7. Type `slm off` and `slm on`.
8. Type `restart`, then do 1 and 2 again.
9. Close the bar with its ✕. Everything must stop, and no model server may be left running.
10. Start it again with `--gesture` at the end of that line, and try the head pointer, a smile and one hand gesture.

## Out of scope now

Starting the engine from `Assistant.App`, the icon near the clock, saving settings, hiding the bar, one copy at a time, our
own windows by voice (all stage 3), and the logs and model folders of an installed app (stage 7).
