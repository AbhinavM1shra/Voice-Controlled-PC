# Layers 1–2: decisions, and what comparable systems do

Built 5 Dec 2026 against the architecture doc (Layer 1 · Audio capture, Layer 2 · Activation and
endpointing). Each choice the doc left open, or that implementation details forced, was checked
against published defaults of similar tools before it was made. Values marked *doc* come straight
from the architecture document.

## Layer 1 · Audio capture

| Decision | Choice | What comparable systems / docs do | Why |
|---|---|---|---|
| Capture API | WASAPI shared mode through **NAudio 3.3** low-level `AudioClient` | NAudio 3 makes `WasapiRecorder` the recommended capture class (QPC timestamps, lease-based reads, stream routing) [1]. Its builder offers communications or raw mode but not the Speech category. | Same capture loop as `WasapiRecorder`, plus `SetClientProperties(AudioStreamCategory.Speech)`. Shared mode keeps screen readers on the mic (*doc*). |
| Stream category | **Speech** (switchable: default, communications, raw) | Microsoft lists Communications, Speech and Other as the valid capture categories [2]; drivers map Speech to the Speech mode, "human voice capture (e.g. input to personal assistant)" [3]. Voice Clarity is used by apps in the Communications mode, i.e. calls [4]. | The assistant is a speech recogniser, not a call. Communications stays available for a later barge-in (AEC) experiment. "Rely on the system's capture effects first" (*doc*). |
| Device role | **eConsole** | Microsoft's role table gives "Voice commands" as the capture example for eConsole; eCommunications is "Chat and VoIP" [5]. | Matches the use. |
| Following the default device | **Automatic stream routing** (`DEVINTERFACE_AUDIO_CAPTURE`, Windows 10 1607+) + `IMMNotificationClient` for events | Microsoft added stream routing for WASAPI clients in 1607 [6]; NAudio 3 exposes it (`WithDefaultDeviceStreamRouting`) [1]; the Rust `cpal` library switched default devices to the same mechanism [7]. | A headset plugged in mid-session needs no reopen. The notification still tells Layer 2 to end the open utterance and the status bar the new mic name. Falls back to reopen-on-notification. |
| 16 kHz conversion | Ask the **engine** for 16 kHz mono float (`AUTOCONVERTPCM` + `SRC_DEFAULT_QUALITY`); fallback: device format + managed **WDL 64-tap sinc** resampler | NAudio's recorder uses the same engine flags when a format is requested [1]. NAudio's notes say its old linear+IIR resampler "lost about 2 dB at 10 kHz and 20 dB at 18 kHz and let aliasing through", which is why 3.4 makes sinc the default [8]. | Measured here: flat to 6 kHz (−0.1 dB), −1.7 dB at 7 kHz, −56 dB at 10 kHz and over −100 dB from 12 kHz on 48→16 kHz. WAV replay uses the same path as the mic. |
| Reads | Poll every **40 ms**, **1 s** buffer (event-driven optional); capture thread in MMCSS's "Audio" class | NAudio's classic capture polled every half buffer [1]. | A quarter of the wake-ups of event-driven reads (one per ~10 ms engine period); Layer 2 works in 32 ms frames anyway. The buffer was 200 ms until 7 Dec; after an unexplained gap split an utterance on the laptop it became 1 s (no added latency when polling), and lost audio is reported as a glitch. A glitch on the same stream no longer ends the utterance (the laptop's driver flagged one every ~13 s, idle or not); only a new session or a new default microphone does. |
| Pre-roll | **2 s RAM ring buffer**, never written to disk (*doc*) | — | Holds the 0.5 s talk-key lookback plus the 0.3 s leading pad. |
| Timestamps | WASAPI's per-packet **QPC** position; `Stopwatch` for key presses | WASAPI reports each packet's QPC time in 100-ns units [1]. | Key presses and samples share one clock, so a press maps to the exact sample. |
| Echo | **Half-duplex**: `BeginPlayback`/`EndPlayback` close the gate, plus a 150 ms guard (*doc*) | — | No echo canceller needed for the PoC. |
| Windows mute (added 8 Dec) | Follow the capture endpoint's **mute** (`IAudioEndpointVolume`: read on open, then change notifications; for a routed stream the current default microphone) and report it as `CaptureStatus.DeviceMuted` | A muted endpoint still delivers packets, all silence. | On 8 Dec the bar heard nothing for a whole run because the microphone was muted, and nothing said so. |

## Layer 2 · Activation and endpointing

| Decision | Choice | What comparable systems / docs do | Why |
|---|---|---|---|
| Talk key | **Right Shift** (changed from Right Ctrl on 5 Dec), swallowed by a `WH_KEYBOARD_LL` hook; any key via `--talk-key` | Wispr Flow and OpenWhispr hold Ctrl+Win on Windows [9][10]; Handy uses Ctrl+Space [11]. NVDA and JAWS use CapsLock (laptop layout) or Insert as their modifier [12]. Some laptops replaced Right Ctrl with the Copilot key [13]. A key given to push-to-talk stops doing its usual job: Wispr Flow's Caps Lock no longer toggles capitals [9], and Camfrog's Shift+Z hotkey blocks a capital Z [25]. | One key is easier than a chord for motor-impaired users, and every keyboard has a Right Shift (no Copilot-key remap); Ctrl+Win chords collide with Windows' own Ctrl+Win shortcuts; CapsLock and Insert collide with screen readers. Swallowing the key means a held modifier never combines with keys Layer 7 types; the cost is that capitals come from Left Shift. The Shift escape ("force typing") becomes the other Shift: Left Shift + Right Shift. Copilot key proper needs MSIX (*doc*, week 2). |
| Typing with the talk key held | A physical key other than a modifier going down during a press **ends the press and drops what it captured** (`TalkKeyUp` + `CancelUtterance`; in hands-free mode only the press ends). Such a press never counts as a tap, and any typing between two taps breaks the double tap. Modifiers never interrupt. A cancel during the release tail stops listening at once. | OBS users report Shift cutting their push-to-talk as a bug [26]. | Right Shift is a typing key: "The" typed with Right Shift out of habit must not open the mic for a moment or toggle hands-free listening. Keeping modifiers out leaves Left Shift + Right Shift usable. |
| Windows accessibility shortcuts | While a Shift key is the talk key, **pause the Sticky Keys (Shift ×5) and Filter Keys (Right Shift held 8 s) shortcuts** with `SystemParametersInfo`: only the shortcut and its prompt, only if the feature is off, `fWinIni = 0` (this sign-in only), restored on exit | Holding Right Shift for 8 s toggles Filter Keys [22]; pressing Shift five times triggers Sticky Keys [23]. Microsoft's guidance for games pauses these shortcuts the same way, leaves them alone when the feature is in use, and restores them on exit [23]. In Windows' input path the accessibility procedures (Filter Keys, Sticky Keys) run before the key event is processed further [24]. | A dictation hold easily passes 8 s, and five commands in a row are five Shift presses; either prompt would take focus mid-command. Swallowing the key in the hook is not relied on to stop them, given [24]. |
| Lost key-up (added 7 Dec) | While the talk key is held, Windows' **auto-repeat** proves it is still down; if repeats were seen and then stop for **1.5 s**, the key-up was lost and the press ends (at the last repeat). Without repeats (or once another key takes over the repeating) only the 2-minute safety release applies. At start-up a `[keys] Warning:` line says why a Shift shortcut could not be paused. | A held key sends repeated key-downs and one key-up [27]; low-level hooks do not flag repeats, so hook libraries infer them from keys already down [28]. Modifiers such as Shift repeat too [29]. | On 6 Dec a Windows accessibility prompt (EaseOfAccessDialog) appeared during an 8 s+ hold and the key-up never reached the hook: the microphone stayed open for 82 s and transcribed the room. |
| Injected input | Ignore events stamped with our `dwExtraInfo` marker; accept other injected input as the talk key, but no injected key counts as typing (since 9 Dec) | — | The assistant cannot press its own talk key; on-screen keyboards and switch interfaces still can. An injected key is never the user typing, so the assistant still typing the last sentence, or an injection that missed the marker (FlaUI's `Keyboard` always sends `GetMessageExtraInfo()`), cannot cancel the next press. |
| Hands-free toggle | API for "start/stop listening" (*doc*) + **double-tap** of the talk key | Wispr Flow starts hands-free dictation by double-tapping its push-to-talk shortcut within half a second [14]. | Lets a user switch modes without speaking first. |
| Release tail | Keep listening up to **300 ms** after release if still speaking; end at once if not | Chat apps offer a "push-to-talk release delay" because people let go before the last word ends [15][16]. | No clipped last word, and no added latency when the user had already stopped. |
| Talk-key lookback | **500 ms** of audio before the press goes through the VAD | LiveKit's default prefix padding is 0.5 s [17]. | Keeps a word started just before the key. |
| VAD | **Silero VAD 6.3** (MIT, official PyPI release, SHA-256 pinned) through **sherpa-onnx 2.0.3** as a per-frame classifier (*doc*: Silero through sherpa-onnx) | — | sherpa-onnx fixes its min-silence when the detector is created, but our pause changes with the mode, so the endpointer is ours. Using sherpa-onnx's bundled onnxruntime avoids shipping a second `onnxruntime.dll` next to it. |
| VAD details found while building | Min-silence/min-speech **0.001 s**, not 0; **64-sample priming** | sherpa-onnx's C API replaces 0 with its defaults (0.5 s, 0.25 s) [18]; Silero v5/v6 windows carry 64 context samples [18]. | Verified frame by frame against the official model in onnxruntime: sherpa-onnx then reports onset one frame late and ends one frame late; the endpointer corrects both. |
| Threshold | **0.5**, continue while > 0.35 | Silero's segmenter and OpenAI's server VAD default to 0.5 [19][20]; LiveKit deactivates at activation − 0.15 [21]. | Standard. |
| Blips | Open an utterance after **200 ms** of speech (*doc*), gaps ≤ 160 ms allowed | Pipecat waits 0.2 s; Silero's segmenter drops < 250 ms [19]. | Coughs and clicks never reach Layer 3. |
| Endpoint pause | **300 ms** command, **800 ms** dictation (*doc*); spelling 800, sleep 300 | OpenAI server VAD 500 ms [20]; LiveKit 0.55 s (plugin) or 0.25 s plus a turn model [21]. | Commands feel instant; dictation tolerates thinking pauses. Measured: segment out 320 ms / 800 ms after speech ends (frame-quantised). |
| Padding | **300 ms** before speech, **150 ms** after | OpenAI's prefix padding defaults to 300 ms [20]; Silero pads 30 ms each side [19]. | Recognisers need the onset and the final consonant's decay. |
| Long speech | Split at a **200 ms** pause after **15 s**; hard cut at **20 s** (*doc*) with `ContinuesPrevious` | sherpa-onnx, past its max speech length, drops min-silence to 0.1 s and raises the threshold to 0.9 to force a split [18]. | Splits at a breath rather than mid-word; keeps second-pass models inside their windows. |
| Output | `UtteranceStarted` → `UtteranceAudio`* → `UtteranceEnded(AudioSegment)` on a `Channel` | — | Layer 3 streams partial captions from the chunks and finalises on the segment (*doc*: streaming loop, commit on endpoint). The segment carries pauses before/after, trigger, Shift flag, mode, end reason, voiced spans and levels. |
| Session summary (added 8 Dec) | Each listening session (a hold with its lookback and tail, or a hands-free period) ends with **`ListeningEnded`**: frames, speech frames, silent frames (below −90 dBFS), peak and average level, utterances; traced as `listening` | — | A hold that produced no utterance can now say why: all digital silence (a mute Windows may not report) or sound that never looked like speech. A quiet room through the laptop's array measured about −50 dBFS, far above the silence line. |

## Measured here (Linux sandbox, 2 vCPU)

* Silero VAD through sherpa-onnx: 77–131 µs per 32 ms frame, 0.24–0.4 % of one core (Baton measured 0.55–0.65 % on its laptop).
* Real recorded speech (ALSA voice clips, 48 kHz stereo, quiet and with pink noise at −35 dBFS): every word separated by ≥ 300 ms became its own command; dictation merged them; a noise burst, drums, clicks and a 1 kHz tone produced no utterances.
* 87 unit and integration tests pass.

## Not verified here

The WASAPI capture, the keyboard hook, the Sticky Keys / Filter Keys pause and playback are
Windows-only and were compile-checked only; see the checklist in the README.

## Sources

1. NAudio — [WasapiRecorder docs](https://github.com/naudio/NAudio/blob/master/Docs/WasapiRecorder.md) and source (v3.3.0)
2. Microsoft Learn — [AUDIO_STREAM_CATEGORY](https://learn.microsoft.com/en-us/windows/win32/api/audiosessiontypes/ne-audiosessiontypes-audio_stream_category)
3. Microsoft Learn — [Audio signal processing modes](https://learn.microsoft.com/windows-hardware/drivers/audio/audio-signal-processing-modes)
4. Entrepreneur India — [Voice Clarity uses the Communications signal processing mode](https://www.entrepreneur.com/en-in/technology/microsoft-adds-ai-backed-voice-clarity-feature-to-windows/468988)
5. Microsoft Learn — [Device roles](https://learn.microsoft.com/en-us/windows/win32/coreaudio/device-roles)
6. Microsoft Learn — [Automatic stream routing](https://learn.microsoft.com/en-us/windows/win32/coreaudio/automatic-stream-routing)
7. cpal — [WASAPI: create default devices with ActivateAudioInterfaceAsync for stream routing](https://github.com/RustAudio/cpal/pull/754)
8. NAudio — [release notes](https://github.com/naudio/NAudio/blob/master/RELEASE_NOTES.md) (WdlResamplingSampleProvider sinc default)
9. Wispr Flow — [keyboard shortcuts](https://docs.wisprflow.ai/articles/5298382595-route-dictation-directly-to-slack-email-or-calendar-with-keyboard-shortcuts)
10. OpenWhispr — [dictation guide](https://docs.openwhispr.com/guides/dictation.md)
11. Handy — [general settings](https://handy.computer/docs/general)
12. NVDA — [User Guide](https://www.nvaccess.org/files/nvda/documentation/userGuide.html); W3C [public-webapps note on NVDA/JAWS modifier keys](https://lists.w3.org/Archives/Public/public-webapps-github/2020Aug/0743.html)
13. Microsoft Support — [Understand updates to the Copilot key](https://support.microsoft.com/en-us/accessibility/windows/copilot/understand-updates-to-the-copilot-key-on-windows-devices)
14. Wispr Flow — [Use Flow hands-free](https://docs.wisprflow.ai/articles/6391241694-Use-Flow-hands-free)
15. Discord — [Voice input modes and push-to-talk release delay](https://support.discord.com/hc/en-us/articles/211376518)
16. Bohemia feedback tracker — [push-to-talk release delay request](https://feedback.bistudio.com/T152022)
17. LiveKit — [Silero VAD plugin](https://docs.livekit.io/python/livekit/plugins/silero/index.html)
18. sherpa-onnx v2.0.3 source — `sherpa-onnx/c-api/c-api.cc`, `csrc/voice-activity-detector.cc`, `csrc/silero-vad-model.cc`
19. Cekura — [Silero VAD parameters compared with Pipecat and LiveKit](https://www.cekura.ai/blogs/what-is-silero-vad)
20. OpenAI — [Realtime voice activity detection](https://developers.openai.com/api/docs/guides/realtime-vad)
21. LiveKit — [VAD options (deactivation threshold)](https://docs.livekit.io/reference/agents-js/interfaces/agents.inference.VADOptions.html)
22. Microsoft Learn — [Built-in accessibility features](https://learn.microsoft.com/en-us/windows/win32/winauto/built-in-accessibility-features) (Filter Keys: hold Right Shift for eight seconds)
23. Microsoft Learn — [Disabling Shortcut Keys in Games](https://learn.microsoft.com/en-us/windows/win32/dxtecharts/disabling-shortcut-keys-in-games)
24. Windows 2000 source walk-through — [How keyboard data gets translated](https://groups.google.com/g/cn.fan/c/xZgiWmjBLMs/m/my-groups) (`ProcessKeyboardInput` calls `AccessProceduresStream` before `xxxProcessKeyEvent`)
25. Camfrog — [Why can't I type a capital Z in a chat room?](https://help.camfrog.com/support/solutions/articles/47001156519-why-can-t-i-type-a-capital-z-in-a-chat-room-)
26. OBS forum — [Pressing Shift interrupts push-to-talk](https://obsproject.com/forum/threads/bug-report-pressing-shift-interrupts-push-to-talk.160833)
27. Microsoft Learn — [Keyboard Input (Get Started with Win32)](https://learn.microsoft.com/en-us/windows/win32/learnwin32/keyboard-input) (held keys: several key-downs, one key-up)
28. keytap — [Windows backend source](https://docs.rs/crate/keytap/0.4.0/source/src/platform/windows/mod.rs) (repeat detection inferred from keys already down)
29. Blender — [Improved Win32 repeat key filtering](https://projects.blender.org/blender/blender/pulls/109991) (repeating Shift, Ctrl and Alt key-downs)
