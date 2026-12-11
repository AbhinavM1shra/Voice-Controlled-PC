# Requests for the partner repo (Voice-Controlled-PC)

What this repo needs from https://github.com/AbhinavM1shra/Voice-Controlled-PC that its code does
not expose today, and how it is worked around meanwhile. His library is in
`external/voice-controlled-pc` as ordinary files (copied from his 4a4537b on 2026-12-11; a git
submodule before), and only he changes it. His "Layer N" is
our Block numbering as follows: Layers 1-3 = Blocks 1-4, Layer 4 = Block 5, Layer 5 = Block 6,
Layer 6 = Block 12, Layer 7 = Block 10, Layer 8 = Block 7, Layer 9 = Block 11. Within Layers 1-3,
Layer 1 is Block 1 (capture), Layer 2 is Blocks 2 and 3 (activation, VAD, end of utterance) and
Layer 3 is Block 4 (recognition). README.md "Full pipeline" has the whole table.

Up to date with this repo's `voice-pipeline` branch: real voice into Part 2, the Block 9 risk
rules, the Block 5 ports, the recovery commands. Nothing below blocks the main path; each item
has a workaround.

## Open

1. **A public host for Blocks 1-4.** The wiring in `src/VoicePc.Bar.App/VoiceSession.cs` (capture ->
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
    packaged apps and AppIDs). *Workaround:* Block 12 reads Windows' Apps folder (`shell:AppsFolder`)
    itself and starts those apps by `shell:AppsFolder\<AppID>` (2026-12-09).

11. **Word confidence under hotwords.** The field test (README, "Field test") found that a word
    heard right while biased by a hotword can come back near zero. Biased towards "start bullet
    list", Parakeet spells "list" as "▁li" 0.00 "st" 0.04, instead of the "▁l" "ist" 1.00 it
    gives unbiased. Casing splits the probability too: "▁W" 0.35 in "Switch to Word.". His
    `TranscriptBuilder` takes the geometric mean of a word's tokens, and the lowest word becomes
    the utterance's confidence, so a correctly heard command fails Block 9's 0.85 (and, before 2026-12-08, Part 2's). *Ask:*
    report a confidence that does not suffer from the boost, for example the unbiased decode's
    for words both decodes agree on, or a case-insensitive word probability.
    *Workaround:* `HotwordRecheck` (`Assistant.Speech.VoicePc`) wraps his `ISegmentRecognizer`.
    A boosted decode of up to six words under 0.85 is decoded again without hotwords, and
    where the words agree each keeps its better confidence.

## Next joint piece

- **Words for each say key.** Block 11 is his. His bar shows our path now (see Done), with
  `BarFeed`'s short step titles ("Open Notepad") and error codes in words ("app not found")
  meanwhile. The key list is in CONTRACT-CHANGES.md. New since the first list:
  `heard.type_that {heard}`, `deleted.dictation {chars}`, `failed.nothing_to_delete`.
  `heard.type_that` carries the user's words, so the bar must not log them.

## Done

- **His status bar shows our path** (his 4a4537b, 2026-12-08). We asked for the bar in our
  process, with buttons that control our pipeline. He split `VoicePc.Bar` into a WPF library
  with one public entry point, `FeedbackBar` (item 13 of his docs/layer-9-decisions.md); `vpc-bar`
  is now a thin app on it (`VoicePc.Bar.App`). `Assistant.Voice` opens the bar on its own UI
  thread (`--no-bar` leaves it off; never with `--wav`), so the words on it never leave the
  process:
  - `BarFeed` sends his events: his Blocks 1-4's own (never the audio), Part 2's decisions as
    `UtteranceRouted`, Part 2's listening mode as `RoutingModeChanged`, one plan of one step per
    Block 8 intent (`Preview: false`), Block 9's question and the `heard.type_that` hint as
    `UserNotice`s, and a warning when an action is not run because the console is in front;
  - the stop button publishes a `stop` intent on Block 8 at once (`source: pointer`), not behind
    the utterance being handled;
  - the mode buttons become `set_mode` intents (`source: pointer`) after Part 2's own state
    follows (`UnderstandPipeline.Accept`), as if "command mode" had been said;
  - the microphone button goes to his `ActivationController`, as the talk key does;
  - the ? panel lists Part 2's grammar (`BarHelp`), not his.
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
