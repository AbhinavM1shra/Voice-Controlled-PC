# Requests for the partner repo (Voice-Controlled-PC)

What this repo needs from https://github.com/AbhinavM1shra/Voice-Controlled-PC that its code does
not expose today, and how it is worked around meanwhile. His repo is the submodule
`external/voice-controlled-pc`, pinned at 55b6afa, and is never edited here. His "Layer N" is
our Block numbering as follows: Layers 1-3 = Blocks 1-4, Layer 4 = Block 5, Layer 5 = Block 6,
Layer 6 = Block 12, Layer 7 = Block 10, Layer 8 = Block 7, Layer 9 = Block 11.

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

## Next joint piece (not started)

- **His status bar shows `action.result`.** Today `VoicePc.Bar` shows what his own pipeline did.
  On the main path (his Blocks 1-4 -> our Blocks 5-7 -> our Blocks 9-10) it should show our
  `action.result` and Block 11's `say`: "Done", "Block 9 asks: close this window? yes or no",
  "Heard ... say 'type that'". Needs an agreed way for this repo to push results to his bar
  (an event on a shared interface, or the bar hosting Part 2).

## Done

- Talk key, hands-free toggle and `ActivationController.SetMode` are public and used as they
  are: Part 2's mode is pushed to his Block 2 on every change (docs/voicepc-mapping.md, 2b).
- `MutableHotwordSource` takes the screen's names and Part 2's command phrases per snapshot.
