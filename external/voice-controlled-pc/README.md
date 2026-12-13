# Voice PC Control PoC — Layers 1–4 and 9 (feedback bar)

Audio capture (Layer 1), activation and endpointing (Layer 2), speech recognition (Layer 3), the
mode manager and router (Layer 4) and the feedback bar (Layer 9) of the Voice PC Control PoC, in
C#/.NET 10 as the architecture doc specifies. Speech goes in at the microphone; routed decisions come
out for Layers 5 and 8, and `vpc-bar` shows all of it in a Voice Access-style bar at the top of the
screen:

```
WASAPI shared mode (Speech category, follows the default mic, engine → 16 kHz mono float)
  → 32 ms frames → 2 s RAM ring buffer                                               (Layer 1)
  → gate: talk key (Right Shift) · hands-free · half-duplex mute
  → Silero VAD 6.3 via sherpa-onnx → endpointer (300 ms command / 800 ms dictation)   (Layer 2)
  → UtteranceStarted → UtteranceAudio… → UtteranceEnded(AudioSegment)
  → live:  FastConformer streaming (80 ms look-ahead) → TranscriptPartial every 200 ms (Layer 3)
  → final: gain → Parakeet TDT 0.6B v2 + hotwords → TranscriptFinal
           (cased, punctuated, word timings, confidence)
  → mode manager: Command · Dictation · Sleep (follows focus; Spelling shelved)       (Layer 4)
  → router: CommandRoute → Layer 5 · DictationTextRoute / DictationCommandRoute /
            SpellingRoute → Layer 8 · ControlRoute (handled here) · IgnoredRoute
            + UtteranceRouted (closes each utterance's batch of routes)
  → plan runner: one plan per utterance, one step at a time, "stop" halts      (Layers 7/10 skeleton)
            (previewed until Layers 5, 7 and 8 exist)
  → feedback model → status bar: mic · mode · live caption → final text with its commands marked ·
            Now / Next · result · hints · help · history · earcons · screen-reader notices (Layer 9)
```

Why each value was chosen, and what comparable systems use:
[docs/layers-1-2-decisions.md](docs/layers-1-2-decisions.md),
[docs/layers-3-4-decisions.md](docs/layers-3-4-decisions.md) and
[docs/layer-9-decisions.md](docs/layer-9-decisions.md).

## Projects

| Project | Layer | What it holds |
|---|---|---|
| `VoicePc.Core` | shared | `MonoClock` (QPC timeline), `RecognitionMode`, `AudioSegment`, speech, transcript and routing events, JSONL trace |
| `VoicePc.Audio` | 1 | PCM conversion, 16 kHz resampler, framing, `AudioRingBuffer`, `AudioFrontEnd`, WAV replay |
| `VoicePc.Activation` | 2 | `ActivationController`, `PushToTalkKey`, `SileroVad`, `Endpointer`, `ListeningPipeline`, `ListeningHost` |
| `VoicePc.Recognition` | 3 | `RecognitionHost` (live and final workers), `SherpaOfflineRecognizer` (Parakeet, hotwords, confidences), `SherpaStreamingRecognizer` (captions), `ModelCatalog` (pinned models), hotword sources, `GainNormalizer` |
| `VoicePc.Routing` | 4 | `RoutingHost`, `Router`, `ModeManager`, `PhraseGrammar` loaded from a commands.yaml by `CommandsYaml` (control, dictation and command phrases), `SpellingParser`, `AppNameIndex` |
| `VoicePc.Execution` | 7/10 | `PlanRunner` (one plan per utterance, one step at a time, stop at first failure, "stop" halts), `IStepRunner`, `PreviewStepRunner` (until Layers 5, 7 and 8 exist) |
| `VoicePc.Feedback` | 9 | `FeedbackModel` (everything the bar decides: caption, decision, Now/Next, results, hints, spelling, history, earcon and screen-reader cues), `BarState`, `CommandText`, `PhraseDisplay`. No UI framework |
| `VoicePc.Platform.Windows` | 1–4 | `WasapiSpeechCapture` (microphone), `TalkKeyHook` (keyboard hook), device list, `FocusWatcher` (UI Automation: is a text field focused? ignores our own windows), `StartMenuApps` |
| `VoicePc.Listen` | harness | `vpc-listen`: live mic or WAV replay; prints utterances, live captions, transcripts and routing decisions; optional playback and trace |
| `VoicePc.Bar` | 9 | The status bar as a WPF library: `FeedbackBar` opens it on its own UI thread inside any .NET process (docked at the top like Voice Access, or floating; never takes focus; help and history panels; earcons; UI Automation notifications) |
| `VoicePc.Bar.App` | 9 | `vpc-bar`: Layers 1–4 shown in the bar, opened through `FeedbackBar` like any host |
| `tests/VoicePc.Tests` | — | 209 NUnit tests (portable parts, threaded WAV replay, real Silero, Parakeet and FastConformer, feedback model, plan runner) |

Everything targets plain `net10.0` except the bar and `vpc-bar` (`net10.0-windows`, WPF, with
`EnableWindowsTargeting`); the Windows project is marked `[SupportedOSPlatform("windows")]`, so the
solution also builds and tests on Linux.

## The command grammar: commands.yaml (9 Dec)

There is one command grammar, the `commands.yaml` of the Voice-Controlled-PC repo (Part 2's
`data/commands.yaml`); `BuiltInPhrases` was removed. `CommandsYaml` reads it and builds the router's
`PhraseGrammar`, the per-mode hotwords, the bar's titles (by command id) and its "what can I say"
panel (grouped by each command's `action`).

* **Where it comes from**: `--commands <file>` (vpc-listen and vpc-bar), else `$VOICEPC_COMMANDS`,
  else `data/commands.yaml` searched upwards from the app's folder and the current folder. Inside
  a Voice-Controlled-PC checkout (this repo is its `external/voice-controlled-pc`) that finds Part 2's
  file; on its own, pass `--commands` or set the variable. With none, the apps stop with an error
  that says so (exit code 3).
* **How it maps**: `stop`, `pause_listening` and `set_mode` (command, dictation, default, and
  listening while asleep = wake up) are control phrases for the mode manager. List, format,
  new line / paragraph and recovery commands go to the dictation engine. Everything else is a
  command. `only_in: sleep` live only while asleep, `command_mode_only` only in Command mode.
  Slots: `<app>`, `<control>` (element), `<number>`, `<keys>`; `<this>` is "this / that / it".
* **Ids** are commands.yaml's (`open_app`, `click_control`, `list_next`, ...); "what can I say" is
  `what_can_i_say` (`CommandIds.WhatCanISay`).
* **Tests** load `tests/VoicePc.Tests/TestData/commands.yaml`: a copy of Part 2's file plus a few
  test-only commands. `CommandsYamlTests` also loads the real file when it is found above the tests.

## Run it on the laptop

Needs Windows 11, the .NET 10 SDK and about 2 GB of free disk space (1.1 GB of models).

```powershell
# 1. Fetch the models (~940 MB download, every file SHA-256 checked):
#    Silero VAD (Layer 2), Parakeet TDT 0.6B v2 int8 and FastConformer streaming (Layer 3)
powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1

# 2. Build and test (the model tests run because the models are now present)
dotnet build -c Release
dotnet test

# 3. The bar: captions, commands, Now / Next and results at the top of the screen
dotnet run --project src\VoicePc.Bar.App -c Release -- --trace run.jsonl

# …or the console harness, with every timing (both accept the same options)
dotnet run --project src\VoicePc.Listen -c Release -- --trace run.jsonl
```

`-NoLive` skips the caption model (Parakeet alone works too: no caption while you speak, the
transcript appears when you stop). `-VadOnly` fetches only Silero, and `vpc-listen` then runs
Layers 1–2 as before.

Hold **Right Shift** and speak; release. Each utterance prints its Layer 2 line, the live caption
while you speak, then the final transcript and its route:

```
#4   at   8.13s  talk-key       dictation audio 1.19s (speech 0.74s, 1 run)  pause before 1.28s …
   "Next item"  conf 0.94 · parakeet-tdt-0.6b-v2-int8 decode 300 ms · +1100 ms after speech · 24 hotwords
      → dictation command dictation.list_next (isolated exact phrase)
```

Keys in the console: **H** hands-free on/off, **M** next mode (through Layer 4), **A** follow focus
again, **P** playback, **C** or **Esc** cancel ("stop"), **Q** quit. Double-tap Right Shift to toggle
hands-free from any app.

### Talking to it

* **Modes** follow focus: a text field means Dictation, anything else Command (the doc's rule). Say
  "dictation mode" or "command mode" to fix the mode, "default mode" to follow focus again;
  "go to sleep" … "wake up"; "stop listening" /
  "start listening" for hands-free. The `[mode]` and `[focus]` lines show every change.
* **Commands while dictating**: a phrase is a command only if it is an exact command phrase, said on
  its own with a pause (≥ 300 ms) before and after, and recognised confidently (≥ 0.6). So "next
  item" after a pause starts a new list item, while "please click save on the form" stays text.
* **Escapes**: "type …" types the words even if they are a command; "command …" runs them as a
  command; **Left Shift + Right Shift** (talk key with Shift) types whatever you say.
* **Spelling** is shelved for now (7 Dec): nothing enters it — not the phrases ("spelling mode",
  "spell that"), not `--mode spelling`, not the M key. The code stays; to bring it back set
  `RoutingOptions.Spelling = true` and build the grammar with `CommandsYaml.CreateGrammar(path, spelling: true)` from a commands.yaml that
  has spelling commands (Part 2's data/commands.yaml has none since 9 Dec).
  When on, it takes letters, the NATO alphabet, digits and symbols ("cap delta", "one two three",
  "dash"); "backspace", then "done" (or "cancel").
* **Commands** in Command mode go to Layer 5 even without a grammar match ("command, no grammar match
  → Layer 5"), so its LLM fallback and "Did you mean…?" can handle them. Several commands in one
  breath ("open Chrome, close Edge", "scroll down and then show desktop") become one route each.
  A value the grammar cannot confirm ("open note R") is marked "value not recognised" for Layer 5.
  "Um" or "mm-hmm" on their own are ignored.
* **Known limitation until Layer 5's LLM path:** in Command mode a pause of 300 ms ends the
  utterance even while you hold the key, so a long request said with hesitations arrives in pieces.
  Short commands are unaffected.

Prefer another key? `--talk-key RightCtrl`, `--talk-key F9`, … Replay a recording (any OS, any WAV
format) through the identical pipeline, for the week-1 test set:

```powershell
dotnet run --project src\VoicePc.Listen -c Release -- --wav recording.wav --mode dictation
```

Replay runs faster than real time, so a spoken mode switch ("dictation mode") reaches Layer 2 only
after the next few utterances were already cut with the old mode's pause. For recordings that switch
modes, add `--realtime` so they behave as they would live.

All options: `vpc-listen --help` (models folder, `--asr`/`--live` choice, hotword file,
`--command-pause`, `--min-confidence`, `--manual-mode`, threads, …).

## The bar (vpc-bar)

`vpc-bar` runs the same Layers 1–4 as `vpc-listen` and shows them in a bar docked at the top of the
screen, as Voice Access does: maximised windows move down instead of hiding under it, and clicking it
never takes focus from the app you are dictating into. From left to right:

```
 (mic)  [Command    ]  “open chrome close ed…”                         ⟳ NOW 1/2  Open Google Chrome    PREVIEW  ■ ? ⏱ 📌 ✕
        follows focus  ⓘ hint line                                        NEXT  Close Microsoft Edge
```

* **Microphone**: grey = not listening (hold Right Shift); filled = listening, with a ring that follows
  your voice; moon = asleep; warning = microphone problem (the hint says what to do). Click it to turn
  hands-free listening on or off.
* **Mode**: Command, Dictation or Sleeping, and whether it follows focus. Click to cycle
  default → command → dictation.
* **Caption**: your words while you speak (lighter: they can still change), then the final text with
  every command in it shown as a chip, and what the router decided ("2 commands", "Text + 1 command",
  "Not a known command"). The line under it explains surprises ("Typed as text. To run a command while
  dictating, pause before and after it.").
* **Now / Next**: the command running now and the one after it ("Open Chrome, close Edge" in one breath
  is two steps), then the result for a few seconds.
* **PREVIEW**: Layers 5, 7 and 8 are not built yet, so commands and text are shown, not carried out.
  Phrases that are not commands, and apps that are not installed, are reported the way Layer 5 will.
* **Buttons**: stop (while something runs; or say "stop"), what can I say (or say it), history,
  dock/float, close.

Since 11 Dec the status is drawn as the **Voice Island** by default: a dark capsule at the top centre
that grows for what you say, a question (with Yes/No buttons where the host answers them, and a bar
that runs down over the answer window) or the steps running, then shrinks back. `--classic-bar` brings
back the strip described above (`--island` is still accepted and does nothing).

Options of its own: `--classic-bar`, `--float` (with `--classic-bar`), `--no-earcons`, `--no-announce`, `--preview-step <ms>`; everything else
is as `vpc-listen` (`--talk-key`, `--hands-free`, `--mode`, `--models`, `--trace`, …). To watch the
bar without speaking, replay a recording: `--wav recording.wav` (played at real speed).

Since 8 Dec the bar is a library (`src\VoicePc.Bar`) and `vpc-bar` is its own project
(`src\VoicePc.Bar.App`). Five files left over from the move can be deleted from `src\VoicePc.Bar`
(the build already ignores them):

```powershell
Remove-Item src\VoicePc.Bar\Program.cs, src\VoicePc.Bar\BarOptions.cs, src\VoicePc.Bar\VoiceSession.cs, src\VoicePc.Bar\HelpContent.cs, src\VoicePc.Bar\app.manifest
```

### Hosting the bar in another app

`FeedbackBar` opens the bar on its own WPF UI thread inside any .NET process, including a plain
console app, so the words it shows stay in that process (screen readers can read it, as they read
any window; `Announce = false` stops it pushing announcements to them).

* **Project**: reference `src\VoicePc.Bar\VoicePc.Bar.csproj` and target `net10.0-windows`. The host
  needs no `UseWPF`: the WPF runtime comes with the reference (if the build ever says otherwise, add
  `<FrameworkReference Include="Microsoft.WindowsDesktop.App.WPF" />`). Avoid turning on `UseWPF` in
  a console host: it removes `System.IO` from the implicit usings.
* **Events**: everything the bar shows comes from `SpeechEvent`s posted to it — Layers 2–4's stream
  (`RoutingHost.Events`: mic state including Windows' mute, levels, `ListeningEnded` per hold,
  captions, finals, routes, `UtteranceRouted`, modes) and,
  for Now / Next and results, `PlanQueued` / `StepStarted` / `StepFinished` / `PlanFinished`. Send
  `Preview: false` when steps really run (no PREVIEW badge). Questions, warnings and suggestions go
  in as `UserNotice`.
* **Controls**: `OnStop` and `OnModeRequested` (`CommandMode`, `DictationMode`, `AutoMode`, `Wake`)
  are called on a thread-pool thread, so a slow handler never freezes the bar; the microphone
  button toggles hands-free on the `ActivationController` you pass (and earcons pause it while they
  play). Leave a callback null and its control is hidden or only shows state; leave `Help` null and
  the ? button is hidden.
* **Lifetime**: `await bar.Closed` completes when the user closes the bar; `DisposeAsync` closes it.
  Either way the docked strip is given back to the desktop.

```csharp
await using var bar = await FeedbackBar.StartAsync(new FeedbackBarOptions
{
    Activation = activation,                                   // Layer 2: talk key and hands-free
    OnStop = () => intents.Post("stop"),
    OnModeRequested = action => intents.Post("set_mode", action),
});
_ = bar.PumpAsync(routing.Events);                             // captions, transcripts, routes, modes
bar.Post(new PlanQueued(MonoClock.Now, planId, utteranceId, steps, Preview: false));
bar.Post(new StepStarted(MonoClock.Now, planId, 0));           // … StepFinished, PlanFinished as steps run
await bar.Closed;
```

### First check: the bar (not yet run on the laptop)

1. `dotnet build -c Release` builds the bar and `vpc-bar` too (first build downloads the WPF targeting pack).
2. Start it: the bar appears docked at the top; maximised windows shrink below it. The hint says
   "Loading speech models…", then "Ready. Hold Right Shift and speak…".
3. With Notepad focused, click the bar: the caret stays in Notepad (the bar never takes focus), and the
   mode chip stays on Dictation.
4. In Command mode, hold Right Shift and say "open Chrome, close Edge": live caption while you speak,
   then two command chips, "2 commands", NOW 1/2 Open Google Chrome · NEXT Close Microsoft Edge, then
   "Open Google Chrome → Close Microsoft Edge · shown, not carried out".
5. Say "open note R" → "No app called “note r” found" in red with an error sound; say "okay" → "Not a
   command I know: “Okay”", neutral, no sound.
6. In Notepad, dictate "I will click save later" in one breath → caption with "Text"; pause, "new line",
   pause → a chip and "Dictation command".
7. Say "what can I say" → the help panel for the current mode; "stop" closes it.
8. Double-tap Right Shift → rising chime, ring follows your voice; again → falling chime.
9. "go to sleep" → moon, dimmed caption, "Sleeping · say “wake up”"; "wake up" → back.
10. (Spelling is shelved.) "spelling mode" → nothing changes mode: in Command mode it is "Not a known
    command", while dictating it is text.
11. Pin button → the bar floats at the top centre and the screen space comes back; drag it; pin again
    → docked. Switch Windows to dark/light mode → the bar follows.
12. With Narrator on, "open Chrome" → Narrator reads the result. (If not, note it: notifications from
    a background window may be filtered.)
13. Close (✕) → the reserved strip at the top is released at once.
14. Press the mic-mute key (or mute the microphone in Quick Settings) → the mic button turns into a
    crossed-out microphone, "Microphone muted · unmute it with the mic-mute key or in Quick Settings".
    Hold Right Shift → "Your microphone is muted…" in amber, no captions. Unmute → "Microphone on",
    and holding Right Shift captions again. `run.jsonl`: `capture` records carry `"muted":true`, and
    each hold's `listening` record shows `"silent":true`.
15. If the mute key mutes inside the driver instead (Windows still says unmuted), step 14 shows
    no "Microphone muted"; holding Right Shift for a second then gives "No sound from the
    microphone. Is it muted?", which goes away as soon as sound comes back.

## First-check list

### Layers 3–4 (first laptop run 6 Dec: Command mode only; steps 3–8 and 11–12 still to try)

1. Start-up prints `Final pass: parakeet-tdt-0.6b-v2-int8 (… thread(s), hotwords on) · sherpa-onnx 2.0.3`,
   `Live captions: fastconformer-streaming-80ms` and `Hotwords: <n> app name(s)` with n > 24 (the
   Start-menu apps were found).
2. With the console focused (not a text field) say "open notepad" → caption while speaking, then
   `"Open Notepad."` and `→ command app.open {app=notepad}` about 0.5 s after you stop.
3. Click into Notepad → `[focus] text field · …` and `[mode] dictation (follows focus)`. Dictate a
   sentence → `→ text "…"`.
4. In Notepad, pause, say "new line", pause → `→ dictation command dictation.new_line (isolated exact phrase)`;
   say "I will click save later" in one breath → `→ text`.
5. "type next item" → `→ text "next item" ("type")`. "command mode" → `[mode] command (fixed)`;
   "default mode" → `(follows focus)` again.
6. (Shelved 7 Dec — skip.) "spelling mode" no longer switches modes; `--mode spelling` is refused.
7. "go to sleep" → `[mode] sleep`; anything else is `ignored`; "wake up" → back.
8. Esc while speaking → the utterance is cancelled and `control: Stop` is printed.
9. Note the `Speech end → final transcript` median at exit: expect about 0.5–0.7 s for commands and
   about 1.0–1.3 s for dictation (the 800 ms dictation pause plus decoding).
10. Task Manager: about 1.4 GB of memory with both models; CPU near zero while silent.
11. "Open Notepad, close Notepad" in Command mode → two lines, `command app.open {app=notepad}`
    and `command app.close {app=notepad}`, each marked "one of several commands".
12. Hold Right Shift for 10 s without speaking, then release. No Windows prompt should appear. If
    one does, start-up printed a `[keys] Warning:` line saying why (for example Filter Keys turned on
    in Settings > Accessibility > Keyboard), and after you release, the console prints
    `[keys] RightShift's release never reached this app …` within 2 s instead of listening on.

If decoding is slow, try `--asr-threads 2` (or 4) and `--ort-spin`, and note which is faster. A
`[mic] … glitch(es) so far` line means the microphone driver reported lost audio. Since 7 Dec it no
longer splits the utterance in progress; only a change of microphone does.

### Layers 1–2 (checked on the laptop on 5 Dec)

1. Start-up prints `[mic] Capturing: <your mic> · 16000 Hz, 1 ch, float32 (engine converts from …) · Speech category; follows the default device (stream routing)`.
2. Hold Right Shift, say "open notepad", release → one line with `talk-key`, ending `Pause` or `Released`.
3. Start talking a moment *before* pressing → the playback (`--playback`) still has the first syllable.
4. Release mid-word → the last word is complete in the playback (300 ms release tail).
5. Left Shift + Right Shift → `talk-key+shift`.
6. Double-tap Right Shift → hands-free on; speak without the key; double-tap → off.
7. Plug in a headset (or change the default mic in Settings) mid-session → a new `[mic]` line, capture continues.
8. Turn off *Settings > Privacy & security > Microphone > Let desktop apps access your microphone* → `AccessDenied` with instructions; turn it back on → capture resumes by itself.
9. Right Shift no longer reaches other apps while this runs (it is swallowed); Left Shift still types capitals; other keys are unaffected.
10. `run.jsonl` has an `utterance_ended` record per utterance with `endpoint_latency`, and a `listening`
    record per hold or hands-free period (since 8 Dec): `utterances`, `speech_frames`, `silent_frames`,
    `peak_dbfs`, `level_dbfs`, `silent`. A hold that produced nothing shows why: `"silent":true` (all
    digital silence: the microphone is muted) or no `speech_frames` (sound, but nothing like speech).
    vpc-listen prints `[mic] Heard nothing … the microphone sent only silence` for a silent hold, and
    `MUTED in Windows` on `[mic]` lines while Windows has it muted.
11. Start-up prints the `[keys]` line. Hold Right Shift for 10 s, then press it five times in a row → no Filter Keys or Sticky Keys prompt. Quit with **Q**; pressing Shift five times now shows the Sticky Keys prompt again (if its shortcut was on before).
12. In Notepad, hold Right Shift and type a letter → the letter appears in lower case and the console shows no utterance (or one ending `Cancelled`).

If a step fails, try `--category default`, `--no-engine-convert` or `--event-driven` and note which
one fixes it.

## Using Layers 1–4 from Layers 5 and 8

```csharp
var activation = new ActivationController();
var vad = new SileroVad(new SileroVadOptions { ModelPath = @"models\silero_vad.onnx" });
await using var listening = new ListeningHost(new WasapiSpeechCapture(), vad, activation, new ListeningOptions(), trace);

// Layer 3: final pass with hotwords, plus live captions.
var parakeet = ModelFiles.Locate(ModelCatalog.ParakeetTdtV2Int8, "models")!;
var fastConformer = ModelFiles.Locate(ModelCatalog.FastConformerStreaming80ms, "models")!;
parakeet.EnsurePresent();
fastConformer.EnsurePresent();
using var final = new SherpaOfflineRecognizer(new SherpaOfflineOptions { Model = parakeet, EnableHotwords = true });
using var live = new SherpaStreamingRecognizer(new SherpaStreamingOptions { Model = fastConformer });
var grammar = CommandsYaml.CreateGrammar(CommandsYaml.Find()); // data/commands.yaml (or --commands / $VOICEPC_COMMANDS)
var byMode = new ModeHotwordSource(new Dictionary<RecognitionMode, IReadOnlyList<string>>
{
    [RecognitionMode.Command] = GrammarHotwords.ForMode(grammar, RecognitionMode.Command),
    [RecognitionMode.Dictation] = GrammarHotwords.ForDictation(grammar),
    [RecognitionMode.Spelling] = [.. HotwordLists.Spelling, .. GrammarHotwords.ControlFor(grammar, RecognitionMode.Spelling)],
    [RecognitionMode.Sleep] = GrammarHotwords.ControlFor(grammar, RecognitionMode.Sleep),
});
var onScreen = new MutableHotwordSource();          // Layer 6: onScreen.Set(names) on every snapshot
var hotwords = new CompositeHotwordSource(onScreen, new StaticHotwordSource(appNames), byMode);
await using var recognition = new RecognitionHost(listening.Events, final, live, hotwords, new RecognitionOptions(), trace);

// Layer 4: modes and routing. It drives the ActivationController (mode, hands-free, cancel) itself.
await using var routing = new RoutingHost(recognition.Events, activation, new RoutingOptions(), grammar, trace);
routing.Router.Grammar.Slots.SetVocabulary("app", appIndex.Contains);   // Layer 7's app index
using var talkKey = new TalkKeyHook(activation);    // Right Shift; double tap = hands-free

routing.Start();
recognition.Start();
listening.Start();

await foreach (var e in routing.Events.ReadAllAsync())
{
    switch (e)
    {
        case TranscriptPartial p:     /* status bar caption: p.Text */ break;
        case CommandRoute c:          /* Layer 5: c.Match (id + slots), or c.Normalized for the LLM fallback */ break;
        case DictationTextRoute t:    /* Layer 8: insert t.Text (spoken punctuation still in words) */ break;
        case DictationCommandRoute d: /* Layer 8: d.Match.Id, e.g. "dictation.list_next", slots in d.Match.Slots */ break;
        case SpellingRoute s:         /* Layer 8: s.Action (Characters, Backspace, Done, Cancel), s.Characters */ break;
        case ControlRoute ctl:        /* already carried out (mode, listening, stop); show it */ break;
        case RoutingModeChanged m:    /* status bar: m.Mode, m.Policy (Auto or Manual) */ break;
    }
}

// Layer 6 reports focus (the harness uses FocusWatcher meanwhile):
routing.ReportFocus(new FocusInfo(IsTextInput: true, IsPassword: false, "notepad", "Edit", null));
routing.RequestStop();                               // Esc: cancel and announce "stop"
// Layer 7 must stamp its SendInput events with InputMarker.Value in dwExtraInfo.
```

Every event of Layers 2 and 3 is passed through to `routing.Events`, so one reader sees the whole
story in order. Route events carry `SpeechEnd`, so Layers 5 and 8 can log speech-to-action latency.
After the routes of each final transcript comes an `UtteranceRouted` with all of them, so a chain
("Open Chrome, close Edge") is known to be complete.

Layers 5, 7 and 8 plug into the plan runner, which the bar already shows:

```csharp
// Implement IStepRunner (one step at a time, honour the cancellation token: it is "stop" / Esc).
var plans = new PlanRunner(myRunner, describe: route => CommandText.Title(route), trace: trace);
plans.Start();
// For every routing event: plans.Observe(e);  its PlanQueued / StepStarted / StepFinished /
// PlanFinished events go to the FeedbackModel (vpc-bar does this). Questions and suggestions
// ("Did you mean “close Word”?") go to the bar as UserNotice events.
```

## Privacy

Audio lives only in the 2 s ring buffer and in the open utterance; nothing is written to disk. The
optional trace (`--trace`) now holds what was said: partial and final transcripts and routing
decisions, alongside timings and levels. It never holds audio, and never the name of a focused
element (only whether it is a text or password field). `*.jsonl` is in `.gitignore`.

## Notes

* NuGet versions (central, in `Directory.Packages.props`): NAudio 3.3.0, org.k2fsa.sherpa.onnx 2.0.3,
  NUnit 4.5.1. No new packages for Layers 3–4. If NuGet does not have sherpa-onnx 2.0.3 yet, use the
  newest 2.0.x and run `dotnet test`.
* Model licences: Parakeet TDT 0.6B v2 is CC-BY-4.0 (credit NVIDIA in anything shipped); the
  FastConformer caption model is under NVIDIA's NGC Terms of Use (review before shipping; `--live none`
  runs without it). Details in [models/README.md](models/README.md).
* sherpa-onnx passes model paths to native code as ANSI; keep the repository in a folder whose path
  has only ASCII characters.
* The low-level hook and UI Automation see nothing while an elevated window or the secure desktop has
  focus (a documented non-goal).
* Moonshine, the architecture doc's first choice for streaming, is not wired in yet; see
  [docs/layers-3-4-decisions.md](docs/layers-3-4-decisions.md). `IStreamingRecognizer` is the plug point.
