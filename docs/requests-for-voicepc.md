# Requests for the partner repo (Voice-Controlled-PC)

What this repo needs from https://github.com/AbhinavM1shra/Voice-Controlled-PC that its code does
not expose today, and how it is worked around meanwhile. His repo is the submodule
`external/voice-controlled-pc`, pinned at 55b6afa, and is never edited here. His "Layer N" is
our Block numbering as follows: Layers 1-3 = Blocks 1-4, Layer 4 = Block 5, Layer 5 = Block 6,
Layer 6 = Block 12, Layer 7 = Block 10, Layer 8 = Block 7, Layer 9 = Block 11. Within Layers 1-3,
Layer 1 is Block 1 (capture), Layer 2 is Blocks 2 and 3 (activation, VAD, end of utterance) and
Layer 3 is Block 4 (recognition). README.md "Full pipeline" has the whole table.

Up to date with this repo's `voice-pipeline` branch: real voice into Part 2, the Block 9 risk
rules, the Block 5 ports, the recovery commands. Nothing below blocks the main path; each item
has a workaround.

## Open

1. **A public host for Blocks 1-4.** The wiring in `src/VoicePc.Bar/VoiceSession.cs` (capture ->
   `ListeningHost` -> `RecognitionHost`, the talk key, model loading) lives in an app project, so
   `Assistant.Speech.VoicePc` repeats it. A public `SpeechPipeline.Create(options)` in a library
   project (without `RoutingHost`) would keep the two in step.
   *Workaround:* `VoicePcSpeechSource.Create` repeats the wiring; see docs/voicepc-mapping.md.

2. **Model setup and listen options public.** `ModelSetup` and `ListenArgs` are internal to
   `VoicePc.Listen`, so the rules for finding the models folder and for building
   `SherpaOfflineOptions` / `ListeningOptions` from the command line are repeated here.
   *Workaround:* `ModelsFolder.Resolve` (`--models`, `$VOICEPC_MODELS`, then `models/` or
   `external/voice-controlled-pc/models/` upwards) plus his public `ModelFiles.Locate`,
   `EnsurePresent` and `VerifyHashes`.

3. **Shift with the talk key ("force typing").** `AudioSegment.ShiftHeld` has no field in the
   frozen contract v1, so Part 2 cannot honour it. *Workaround:* none; the spoken escapes
   ("type ...", "literal ...") do the same. Needs a contract v2 field (for example
   `speech.final.force: "text"`), to be agreed in the v2 proposal.

4. **End reasons with no contract value.** `Muted`, `DeviceChanged` and `Flushed` map to
   `silence`, the nearest. Either a v2 contract adds them, or Block 2 could say which of them
   should be treated as a cut-off (and so never acted on).

5. **Decode start time.** `TranscriptFinal.Time - Segment.SpeechEnd` mixes the end-of-speech
   pause, queueing and decoding; `Transcript.DecodeTime` gives decoding alone. A
   `Transcript.DecodeStartedAt` would split the queueing out of the console's timings.

6. **Focus events instead of polling.** `FocusWatcher` polls every 250 ms, so the mode (and
   Block 2's pause length) can be up to 250 ms late after a click. A UI Automation
   focus-changed event would make it immediate. *Workaround:* the full control read also runs
   at every start of speech, and the mode is recomputed from it.

7. **FastConformer live captions licence.** Off by default here (`--live-captions` turns them
   on) until the NVIDIA NGC terms for `FastConformerStreaming80ms` are settled.

8. **Start-menu entries with their paths.** `StartMenuApps.DisplayNames()` returns names only,
   and Block 10 needs something to start. A `StartMenuApps.Entries()` giving (display name,
   shortcut path) would do. *Workaround:* `StartMenuShortcuts.Paths()` in `Assistant.Voice`
   lists the same two folders for each shortcut's path; his scan still decides which names exist.

9. **Aliases per app, and the built-in alias table.** `AppNameIndex` gives the set of spoken
   names but not which app each belongs to, and its built-in aliases ("browser" -> Edge,
   "mail" -> Outlook) are private. *Workaround:* one `AppNameIndex([name])` per app to get that
   app's aliases; the built-in aliases are left out (they have no shortcut here, and would make
   "files" or "mail" an app name in ordinary sentences).

10. **Packaged apps.** Windows 11's Notepad, Calculator, Settings and other Store apps have no
    shortcut in the Start-menu folders, so the index misses them (his Layer 7 plan mentions
    packaged apps and AppIDs). *Workaround:* Block 10's own app table starts the common ones.

## Next joint piece (in progress)

- **His status bar shows our path.** At 55b6afa `VoicePc.Bar` is its own app (`vpc-bar`) with
  `internal` window classes, and it starts its own pipeline. His apps only preview steps: nothing
  of his acts yet, and `run.jsonl`'s `app.open` lines are router decisions only. So the bar
  should show our path (his Blocks 1-4 -> our Blocks 5-7 -> Block 8 -> our Blocks 9-10).
  - **His side (offered, 2026-12-08):** move the windows, theme, earcons and docking into a WPF
    class library. Its public entry point would take a stream of his events instead of starting
    his pipeline, plus optional callbacks for the bar's mic, mode and stop buttons. `vpc-bar`
    becomes a thin app on top of it.
  - **Our answers:** host it in process, on its own WPF UI thread in `Assistant.Voice` (a plain
    console app, not WinUI 3). There is no named pipe, so the words on the bar never leave the
    process. The buttons control our pipeline: stop and mode come back as callbacks that we
    publish on Block 8 as `stop` / `set_mode` intents (`source: pointer`); the mic goes to his
    talk-key / hands-free switch, as today.
  - **Our side (done):** `BarFeed` in `Assistant.Voice` produces his events, checked by
    `BarFeedTests` through his own `FeedbackModel`:
    - his Blocks 1-4 events, unchanged (`VoicePcSpeechSource.OnEvent`; never the audio);
    - Part 2's decisions as `UtteranceRouted`;
    - one plan of one step per Block 8 intent (`PlanQueued` with `Preview: false`, then
      `StepStarted`, `StepFinished` and `PlanFinished`);
    - Block 9's question as a `UserNotice` Question held for its 10 s window;
    - the `heard.type_that` hint as a `UserNotice` Hint.
  - **Still open:** words for each say key (Block 11 is his). `BarFeed` uses short step titles
    ("Open Notepad") and error codes in words ("app not found") meanwhile. The key list is in
    CONTRACT-CHANGES.md. New since the first list: `heard.type_that {heard}`,
    `deleted.dictation {chars}`, `failed.nothing_to_delete`. `heard.type_that` carries the
    user's words, so the bar must not log them.

## Done

- Talk key, hands-free toggle and `ActivationController.SetMode` are public and used as they
  are: Part 2's mode is pushed to his Block 2 on every change (docs/voicepc-mapping.md, 2b).
- `MutableHotwordSource` takes the screen's names and Part 2's command phrases per snapshot.
- `StartMenuApps` and `AppNameIndex` are used as they are for Block 12's app index: Part 2's
  `<app>` slot, Block 4's fixed hotwords (his display names) and Block 10's open_app.
- From his Block 5 (`Router`, `BuiltInPhrases`, `ModeManager`), ported into Part 2 rather than
  referenced, since his Block 5 is not on the main path: chaining with "and" / "then" (up to 4),
  the command-mode-only short forms, and "default mode".
- The recovery commands ("type that", "make that a command", "scratch that") need nothing from
  his code. "scratch that" now does what his Block 5's `dictation.scratch` does: removes the last
  dictation, here by Backspace for the length Block 10 logged. One level only, where his phrase
  list suggests more. His `dictation.scratch` also takes "delete that" and "undo that"; here
  "delete that" stays a plain `delete` (`not_supported`), since in command mode it can mean the
  selection, and "undo that" is Ctrl+Z.
- His WAV replay (`--wav` in `Assistant.Voice`) checks new phrases end to end through his
  Blocks 1-4 with no microphone: a file in, contract messages out, nothing written.
