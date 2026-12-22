# Changes of 22 Dec 2026 (branch `vision-lane`)

## 1. A stuck key no longer holds every gesture back

**The bug:** with `--gesture=hands`, every gesture was held back as `user_input` ("you used the keyboard or
mouse just now") although nobody touched either.

| Session | Gestures | Held back |
| --- | --- | --- |
| 20261221-190937-808e | 265 | 0 |
| 20261222-122423-897c | 33 | 33 |
| 20261222-123547-8640 | 97 | 97 |

**The cause:** Windows reported the Next Track media key (0xB0) as down. The watch counted any key that reads
as down as input, on every frame, so one such key blocked gestures for good.

**Where the key came from:** not known. `logs/act-log.jsonl` has no Next Track press by this app, ever. Music was
playing at the time, so headphones, a keyboard or a music app may have sent the key without its release. The
talk-key hook is not it (another key).

**Changes:**
- A key or mouse button counts while it is down, for at most `gesture.stuck_key_ms` (new, 3000). After that it
  is left out until it is released, and gestures go on at once.
- Other keys, buttons and mouse moves still pause gestures beside a stuck key. `hands.quiet_after_input_ms`
  stays 1500. A key already down at the start follows the same rule.
- The console (and the bar) says "Key 0xB0 seems stuck; ignoring it.", once a run for each key.
- `--gesture-window` says why gestures are held back: which key, for how long and how often, or the mouse. On
  screen only: no key code goes to a log, a recording or any other file.
- The decision is in `src/Assistant.Vision.Core/UserInput.cs` (no Windows calls); `UserInputWatch` only reads
  Windows. The face gestures use the same rule.

**Good to know:**
- A key you really hold for more than 3 s, such as an arrow key to scroll, stops pausing gestures too.
- A key that keeps going down and up is not stuck by this rule and still blocks. The window would show
  "12 times in 10 s".

**Found on the way, not changed:**
- The talk-key hook can swallow a key-up whose key-down it never saw: `docs/requests-for-voicepc.md`, 2.
- `Win32Input.Press` does not release a chord's keys if Windows refuses one partway, or if the app is killed in
  the middle of it.

**Tests:** Vision 360, Act 568, Voice 363, VoicePc 166 (2 skipped), Understand 1670, all passing. The user
ran it live with the camera on 22 Dec: it works.

**Try:** `scripts\run.ps1 --gesture=hands --gesture-window`, hands off the keyboard and mouse. "Held back" goes
away about 3 s after the picture appears, gestures work, and typing pauses them for 1.5 s.

## 2. The size of the language model's cache, for every session

**Asked for:** see how big the model's prompt cache gets after 10 minutes, 2 hours and so on.

**Changes:**
- `scripts/ovms-gpu.ps1` starts the server with its metrics page on, for the cache's size and how full it is.
- `logs/cache/<session>.csv` gets a line every 30 s and one at the close; `logs/cache/sessions.csv` has one line
  per session. Numbers only, no words. A killed session gets its line at the next start.
- The console command `cache` shows the size now.
- `SlmUsage` counts the requests, their tokens and how many the server reused (`cached_tokens` in its answers).
- Code: `src/Assistant.Voice/CacheLog.cs`, `src/Assistant.Understand/Assist/SlmUsage.cs`.

**Measured** with a tiny random 2-layer model on the GPU (same tokenizer, a second Qwen3-4B did not fit in RAM):
- The cache was as big as the largest request so far. More requests, or other ones, did not add to it: old text was
  dropped to make room.
- 1.14 bytes a number (the GPU's default). For Qwen3-4B (36 layers) that makes about 0.3 GB for a prompt of 3,700
  tokens. This is worked out; the first real session's file will show it.
- With the real planner prompt, all but about 15 of 3,823 tokens were reused from the second request on.

**Not checked:** the real Qwen3-4B with the new start, and a long session.

**Tests:** Vision 360, Act 568, Voice 369, VoicePc 166 (2 skipped), Understand 1670, all passing.

## 3. Two fingers up / down: the top / the end of the page

**Asked for:** two fingers up or down go to the top or the end of the page.

**Changes:**
- Two fingers held up for `hands.page_hold_ms` (new, 800) press Ctrl+Home; held down, Ctrl+End. Once a hold.
- Only one finger (and the finger wag) scrolls now. `page_hold_ms: 0` brings back the two-finger scroll.
- Two fingers right / left still change tab.
- One finger or two is decided by the last 0.25 s, because the middle finger flickers in the camera's reading.

**Replayed on the recordings of 21 and 22 Dec** (10 runs): in the two runs with one-finger scrolling only, no jump and the
same scrolls as before. In every run the other gestures fired exactly as before. The jumps come where two fingers were held,
which scrolled then.

**Good to know:** the keys go to the window in front, not to the one under the pointer. With the cursor in a text box they
move it to the start or the end of that text.

**Tests:** Vision 367, Act 568, Voice 369, VoicePc 166 (2 skipped), Understand 1670, all passing. Not tried live yet.

## 4. Volume with the thumb, mute with the little finger

**Asked for:** thumbs up / down for the volume and the little finger for mute, without mixing them up with yes / no.

**Changes:**
- No question open: thumbs up / down held 0.5 s changes the volume 2%, again every 150 ms while held.
- A question open: thumbs answer it, as before. The volume does not move.
- One hold does one thing (`src/Assistant.Vision.Core/ThumbRules.cs`):
  - A thumb already up when a question comes does not answer it. Lower it 0.3 s, then show it again.
  - After an answer, the same hold does not go on to the volume or to the next question.
  - For 2 s after a question goes, a thumb does nothing.
- Risky questions still want a spoken yes.
- The little finger alone, held 1 s: mute, or sound again. The thumb must be tucked in (thumb out is paste).
- The volume is set directly, not by keys, so it is not blocked while an administrator's window is in front.
- Turning the volume down no longer unmutes (spoken "quieter" too). Turning it up, or naming a level, does.

**Replayed on 14 recordings of 21 and 22 Dec** (about 95 min, no question assumed open): at first 16 holds would have moved
the volume, by up to 118% in one run, because a resting hand was read as thumbs up. The volume now wants the thumb clearly
out and the fingers folded: 5 holds in 2 runs are left (+40% and +4%). The little finger never fired.

**Good to know:** the volume can still move by accident when a hand rests with the thumb out. `hands.volume: false` turns it off.

**Tests:** Vision 384, Act 571, Voice 369, VoicePc 166 (2 skipped), Understand 1670, all passing. Not tried live yet: neither
the gestures in front of the camera nor a real question.

## 5. Gestures no longer blocked after an app is opened by voice

**The bug:** in the run of 15:28, 281 gestures (262 scrolls, 19 key gestures) were refused with "the intent was for Code".
Each one came after "open ..." was said, in another app than the one opened, until the next words.

**Cause:** a gesture carries the last utterance's id, so Block 10 took it for a further step of "open VS Code" and held it
to VS Code.

**Fix:** (`Executor.cs`) a gesture is checked against the app that was in front when it was made, and does not change which app
the spoken steps are for. Spoken steps, and pointing while speaking, are checked as before.

**Tests:** 4 new ones; the block was reproduced before the fix. Vision 384, Act 575, Voice 369, VoicePc 166 (2 skipped),
Understand 1670, all passing. Not tried live yet.

## 6. The head pointer shakes about half as much

**Asked for:** use the 1€ filter and a Kalman filter to make the head pointer steadier.

**Found:** a 1€ filter was there since 18 Dec, but its settings (1.0, 0.01) made it a nearly fixed smoother: it hardly opened up
when the head turned. One degree of head turn is 65-77 px, so the camera's noise alone moves the cursor.

**Changes:**
- A position-only Kalman filter runs first, then the 1€ filter with new settings (`KalmanFilter`, `HeadSmoother` in
  `HeadPointer.cs`). New: `pointer.kalman_drift_deg` (1.0), `kalman_noise_deg` (0.3, 0: off). Changed: `min_cutoff_hz` 0.2, `beta` 0.2.
- Shake at rest on two recordings: 2.9 -> 1.5 px and 3.2 -> 1.6 px. Fast turns follow 64 -> about 52 ms behind the head.
  A small 40 px move takes about 33 ms longer (one camera frame).
- A Kalman filter that also tracks speed shook least, but swung up to 78 px past the target after a fast turn: not used.

**If it still shakes:** `pointer.steadiness` 0.6 or 0.7 (steadier, slower in small moves). All figures: `docs/vision-measurements.md`.

**Limits:** only about 20 s of the recordings show the head at rest. The head angle comes from 4 points of the face mesh; using
more points could cut the noise at its source, but the recordings do not hold the points, so this was not tested.

**Tests:** Vision 389, Act 575, Voice 369, VoicePc 166 (2 skipped), Understand 1670, all passing. Not tried live yet.
