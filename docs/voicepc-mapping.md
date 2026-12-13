# Blocks 1-4 (partner repo) -> Part 2: the mapping

`src/Assistant.Speech.VoicePc` runs the partner's Blocks 1-4 in-process and turns what they
emit into contract messages for Part 2. The partner's library is in
`external/voice-controlled-pc` as ordinary files (copied from his 4a4537b on 2026-12-11; a git
submodule before). Only he changes it. The partner calls
these "Layers". His Layers 1-3 are our Blocks 1-4, and his Layer 4 (`RoutingHost`, his Block 5)
is not on this path: Part 2 is.

## Wiring (as his `src/VoicePc.Bar.App/VoiceSession.cs`, minus `RoutingHost`)

| Block | Partner class | Settings here |
| --- | --- | --- |
| 1 microphone | `WasapiSpeechCapture` (or `WavFileSource(path, realTime: true)` for `--wav`) | default device |
| 2 VAD, endpointing, talk key | `SileroVad`, `ListeningHost`, `ActivationController`, `TalkKeyHook` | his defaults: 300 ms pause in command mode, 800 ms in dictation; Right Shift, a double tap toggles hands-free |
| 3 recognition | `RecognitionHost` with `SherpaOfflineRecognizer` (Parakeet TDT 0.6B v2 int8, hotwords on) | 4 threads; SHA-256 of every model file checked at start (`ModelFiles.VerifyHashes`) |
| 3 live captions | `SherpaStreamingRecognizer` (FastConformer) | **off**: its licence is unresolved. `--live-captions` turns it on |
| 4 hotwords | `CompositeHotwordSource(MutableHotwordSource screen, StaticHotwordSource fixed)` | the screen part is replaced per snapshot (below) |

Models: `powershell -ExecutionPolicy Bypass -File external\voice-controlled-pc\scripts\get-models.ps1 -NoLive`
puts `silero_vad.onnx` and `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/` in
`external/voice-controlled-pc/models/` (his script; it checks each file's SHA-256). The adapter
looks there, in `$VOICEPC_MODELS`, or in `--models <dir>`.

## Events

| Partner event | Here | Used for |
| --- | --- | --- |
| `UtteranceStarted` | `OnSpeechStarted(SpeechStart)` | starts the full screen read (Block 12) and the 6b prewarm |
| `UtteranceEnded` | `OnSpeechEnded(SpeechEnd)` | timings; a cancelled utterance is dropped |
| `TranscriptPartial` | `OnPartial` -> `speech.partial` | live captions only (off by default); Part 2 never acts on partial text |
| `TranscriptFinal`, text has letters or digits | `OnFinal` -> `speech.final` | Part 2 |
| `TranscriptFinal`, no letters or digits (`Transcript.IsEmpty`) | `OnNoSpeech` -> `speech.no_speech` | nothing is done |
| `TranscriptFinal` (each) | `OnDecoded(DecodeInfo)`, just before the above | his decode time and hotword count, for the log |
| `RecognitionError`, `CaptureStatusChanged`, `AudioDropped` | `OnNotice(string)` | printed |

## speech.final

| Field | From | Notes |
| --- | --- | --- |
| `t_ms` | `TranscriptFinal.Time` | his MonoClock as app time (`AppClock`: app 0 pinned on the MonoClock when the source is built) |
| `utterance_id` | `Segment.Id` | his ids start at 1 |
| `text` | `Transcript.Text` | as recognised: cased and punctuated ("Toggle bold."). Block 5 normalises |
| `confidence` | `Transcript.Confidence` | his utterance confidence is the **lowest word** confidence. If null: the lowest word's; if none: 1.0 |
| `words[].w` | `TranscriptWord.Text`, trimmed | blank words are dropped; punctuation stays attached ("send.") |
| `words[].start_ms`, `end_ms` | `TranscriptWord.Start`, `End` | offsets from `Segment.StartTime`, the segment's first sample (pre-roll included) |
| `words[].conf` | `TranscriptWord.Confidence` | geometric mean of the word's token probabilities; null when the model gives none |
| `activation` | `Segment.Trigger` | `PushToTalk` -> `push_to_talk`, `HandsFree` -> `hands_free`, `WakeWord` -> `wake_word` |
| `end_reason` | `Segment.EndReason` | see below |
| `profile` | - | always `default` (no stammer profile in his Block 3 yet) |
| `audio_ms` | `Segment.SpeechEnd - Segment.StartTime` | first sample to end of speech |
| `latency_ms` | `TranscriptFinal.Time - Segment.SpeechEnd` | the contract's "end of speech to text ready": the end-of-speech pause (300/800 ms) + queueing + his `DecodeTime`. `DecodeTime` alone is in the log and the console's timings line |
| `model` | `Transcript.Model` | `parakeet-tdt-0.6b-v2-int8` |

**Word times are absolute.** Part 2 rebuilds the utterance start as
`t_ms - latency_ms - audio_ms` (`Targets.Timing`, CONTRACT.md example A). With the two
definitions above that is exactly `Segment.StartTime`, so `start + words[i].start_ms` is
`Segment.StartTime + TranscriptWord.Start` as app time: each word's absolute time. Times
before app 0 clamp to 0.

Worked example (from the tests): app 0 = MonoClock 5 s; segment starts at 10 s, speech ends
at 11.2 s, text ready at 11.6 s; "bold." at +0.72 s. Then `t_ms` 6600, `audio_ms` 1200,
`latency_ms` 400, start 6600 - 400 - 1200 = 5000 (= 10 s), and "bold." at 5000 + 720 = 5720
(= 10.72 s).

### end_reason

| Partner `SegmentEndReason` | Contract |
| --- | --- |
| `Pause` | `silence` |
| `MaxLengthAtPause`, `MaxLengthHardCut` | `max_length` |
| `Released` (talk key let go), `ListeningStopped` (hands-free turned off) | `key_released` |
| `Cancelled` | `cancelled` (his Block 3 sends no final for it, so in practice never seen) |
| `Muted`, `DeviceChanged`, `Flushed` | `silence`: no contract value fits; the nearest |

## speech.no_speech

`utterance_id`, `activation`, `end_reason` as above; `audio_ms` is the whole segment
(`Segment.Duration`).

## Not mapped (no contract field)

- `Segment.ShiftHeld`: his "Shift with the talk key forces typing". Part 2 has the spoken
  escapes ("type ...") instead; carrying it needs a contract field (requests doc).
- `Transcript.DecodeTime`, `Transcript.Hotwords`: in `DecodeInfo`, logged, not in the message.
- `Transcript.LiveText`, `GainDb`; `Segment.PauseBefore/PauseAfter`, `VoicedSpans`, levels.
  Part 2 finds pauses from word gaps.

## Back to Blocks 2 and 4

- **Mode (2b).** One source of truth: Part 2's. `ModeSync` works the mode out from the latest
  snapshot plus any spoken override (`PipelineState.ListeningMode`, or sleep and spelling from
  the router) and calls his `ActivationController.SetMode` when it changes: on every focus
  change, after every utterance (a spoken "command mode", "go to sleep", "wake up"), and before
  the first word. So Block 2 ends speech after 300 ms of pause in command mode and 800 ms while
  dictating.
- **Focus (2c).** His `FocusWatcher` (polls every 250 ms) -> `LiveScreenModel.CaptureFocus()`
  (app and focused field only, no control walk) -> mode and hotwords. The full control read
  starts when speech starts (`UtteranceStarted`), in the background; the transcript waits for it
  only if it is not done. Measured from a WAV replay (Claude desktop app in front, 68 controls):
  221-299 ms from the start of speech, always ready before the transcript (which comes
  400-470 ms after speech ends, in command mode).
- **Hotwords (2d).** On each snapshot: up to 100 on-screen control names plus
  `CommandPhrases.Hotwords(commands, mode)`: the literal runs of every command live in the mode
  ("switch to", "new line", "undo"). While dictating, only phrases of two words or more, so
  prose is not pulled towards "click". His `HotwordLists.WithCapitals` adds capitalised forms.

## Privacy

Audio lives only in memory: his `AudioSegment.Samples`, handed from Block 2 to Block 3 and
dropped. Nothing here passes him a trace (`JsonlTrace`) and nothing writes audio. His code
writes two non-audio files: `bpe.vocab` next to the model (hotwords' token table) and
`%TEMP%\voicepc\ort-no-spin.cfg` (ONNX Runtime threading). The utterance log
(`demo/output/voice-log.jsonl`) holds ids, routes, reasons, confidences, timings and lengths;
words only with `--log-words` (development only).
