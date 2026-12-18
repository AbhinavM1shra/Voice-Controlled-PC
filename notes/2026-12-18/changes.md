# Changes of 18 Dec 2026 (branch `vision-lane`)

One thing was built today, 15:40 to 18:37: **gesture control** (the vision lane), from the brief "gesture
control (vision lane), behind `--gesture`". Point with the head, act with a face or hand gesture, or say
"click this" about what you point at. Ten steps, one commit each, sections 1-10 below. The branch starts
from `feedback-experiment` (5073e6b, the same as `abhinav/voice-pipeline`). **Not pushed.**

The hands-on test plan is [test-cases.md](test-cases.md) (about 90 cases, with how to read the logs);
the short demo is `demo/vision-demo.md` (24 cases). Tests at the end of the day, one project at a time:
Understand 1635, Act 567, Voice 355, VoicePc 166 (2 skipped), Vision 207, all passing. On battery the
formatter timing test (`Formatting_a_dictation_takes_well_under_a_millisecond`) sometimes reads 1.1-2.9 ms
against its 1 ms limit and passes when run again; it did the same before today's work.

**Without `--gesture` nothing changes:** no camera, no models, no new threads, no new commands, no vision
log. The one difference: "camera on" and the other vision commands, said without the flag, get "Gestures
are off. Start with --gesture." on the bar.

Quit every console first (`quit`, or the bar's X), then start with the flag:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\run.ps1 --gesture
```

| Flag | What runs |
| --- | --- |
| (none) | Nothing new |
| `--gesture=mouse` | "click this" and the other pointing phrases, with the ordinary mouse. No camera |
| `--gesture` | Camera, head pointer, face gestures, pointing with the head |
| `--gesture=all` | All that, and hand gestures |
| `--gesture-record` | With one of those: the numbers-only gesture stream, for replay tests |

---

## 1. The flag, the settings and the vision log (Step 1, 84099b8)

**Changes:**
- `--gesture`, `--gesture=mouse`, `--gesture=all`, `--gesture-record`. A wrong value stops the start with a message.
- Every number of the lane is in a new `gesture:` section of `data/understand.yaml` (checked at start; a wrong
  key or value says which). Phrases and face gestures are in a new `data/gestures.yaml`.
- Vision voice commands, said alone: "camera on/off", "gestures on/off", "pointer on/off", "recenter",
  "calibrate", "dwell on/off". They never reach Part 2 or the language model. **Ctrl+Alt+X** turns the camera
  on and off.
- A vision log per run, `demo/output/vision/<session>.jsonl`: numbers, ids and control names only.
- New contract messages (`vision.session`, `vision.stats`, `vision.deixis`, `vision.gesture`, later
  `vision.frame`), all in `contract.schema.json` and `CONTRACT-CHANGES.md`.

**Try:** test cases 1.1-1.6.

## 2. Point with the mouse and say "click this" (Step 2, 076709a)

**Changes:**
- The pointer is sampled 60 times a second. "click this" uses the samples around the word "this": the control
  the pointer was on most of that time is clicked. If no control had most of it, it asks which of two; if
  nothing is named there, it says so and clicks nothing ("click here" clicks the spot).
- Phrases: "click / double click / right click / open / select / what is this", "close that", "click here",
  "scroll (up/down) here", "drag this here".
- They go through Blocks 9 and 10 like speech: a Send button asks first.

**Try:** 2.1-2.14.

## 3. Camera and models (Step 3, a19cf9b)

**Changes:**
- The camera, shared (a Teams call keeps working), 640 x 360 at 30 frames a second, frames in memory only.
- MediaPipe's face detector, face mesh (478 points), blendshapes (52 scores), and with `--gesture=all` the
  palm detector, hand landmarks and gesture classifier. All run in this process with OpenVINO, on the NPU
  (else the GPU). Loading takes about 4 s.
- `scripts\get-vision-models.ps1` downloads them (Apache 2.0, checked by SHA-256). Licences and sources:
  `docs/models.md`. `tools/vision-check` compares our C# results with MediaPipe's own Python package.

**Try:** 0.2, 3.1-3.7.

## 4. Head pointer (Step 4, a7cfae5)

**Changes:**
- Calibration: look at the centre and each corner (about 2 s each). Stored encrypted for your Windows account
  (DPAPI) in `%LOCALAPPDATA%\VoiceAccess\vision-profile.dat`.
- The head's angles are smoothed (1€ filter) and mapped onto the screen. Joystick mode is a setting.
- The pointer snaps to the nearest control within 48 px and keeps it until another is clearly nearer, so it does
  not flicker between neighbours. An outline shows the target.
- The cursor moves with your head. It lets go while you use the mouse yourself, and while Block 10 acts.
- "dwell on": rest on a control for 1 s and it is clicked.

**Try:** 4.1-4.14.

## 5. Face gestures (Step 5, c1d4b8a)

| Gesture | Hold | Does |
| --- | --- | --- |
| Raise eyebrows | 400 ms | click |
| Mouth to your left / right | 500 ms | right click / double click |
| Open mouth, silently | 600 ms | pause or resume the pointer |
| Smile | 700 ms | listen for one sentence without the talk key |
| Tilt head right / left | 500 ms | scroll down / up, again every 0.4 s while held |

- After the head, calibration measures your own range for each gesture (rest, then make it, twice).
- Nothing fires while anyone speaks, with two faces in view, or with the face turned away. Each held-back gesture
  is logged with why.
- The smile asks the partner's code for one-sentence listening; that request is in
  `docs/requests-for-voicepc.md` (we did it on our side for now).

**Try:** 5.1-5.12, 6.1-6.2.

## 6. Hand gestures (Step 6, 0b261c3)

| Gesture | Hold | Does |
| --- | --- | --- |
| Open palm | 400 ms | stop, as saying "stop" |
| Thumbs up / down | 500 ms | yes / no to Block 9's question |
| Pinch | 150 ms | click; held 600 ms it drags until you open the hand |

- A question about a risky control or risky keys wants a spoken yes: a thumbs up gets "Say yes for this one."
- A drag is never left with the button down: opening the hand, the hand leaving the view, camera off or quitting
  all let go.

**Try:** 7.1-7.10.

## 7. The head pointer in "click this" (Step 7, 417d1c3)

**Changes:** "click this" uses whichever pointer moved last: the head's or the mouse's. The log says which
(`pointer_source`).

**Try:** 4.13.

## 8. Recording and replay (Step 8, a6c393b, 1ec0913)

**Changes:** `--gesture-record` writes one line per frame (head angles, 52 blendshape scores, hand scores; never
an image or landmarks). A recorded stream put in `tests/vision-fixtures/` is replayed by the tests through the
same gesture logic.

**Try:** 9.3, 10.1-10.4.

## 9. Measurements, step-downs, and fixes the measuring found (Step 9, 000068b)

**Seen:**
- **During one of my live tests (about 17:38-17:40), gesture actions ran on your screen** although I had
  started with `--no-act`: 10 clicks, 4 scrolls and 2 drags wherever the mouse was, from your hands on the
  keyboard read as pinches (and a resting head tilt read as scrolling). Only the speech side checked `--no-act`.
- The hand models ran before the head pointer moved, adding their time to every cursor move.
- Parakeet's decode time moves by about 120 ms with the power state (battery today), so a stored baseline
  cannot tell what the camera costs.

**Changes:**
- `--no-act` now holds gesture actions back too: `(--no-act: not done)`.
- Gestures wait 1 s (face) or 1.5 s (hands) after your own key, mouse button or mouse move. Logged as
  `user_input`. Only the time is kept, never which key.
- The head pointer moves as soon as the face is done, before the hand models.
- Step-downs, one level at a time when the lane falls behind or Parakeet is clearly slower: 15 frames a second
  while someone speaks, then blendshapes every other frame, then hands off. Back up after 60 s. Each change is
  logged and shown. The slowdown check acts only against a camera-off baseline measured in the same run.
- The camera turns off after 5 minutes with no face, with a message on the bar.
- `vision bench` times every model on NPU, GPU and CPU. `tools\vision-bench\measure-decode.ps1` speaks the old
  voice demo's lines with Windows' own voice and replays them with the camera off and on.
- Smaller: a second face is counted only above the face presence limit, and the gesture stream's file could
  lose its lines on a busy PC.

| Measured | Target | `--gesture` | `--gesture=all` |
| --- | --- | --- | --- |
| Frames a second | at least 25 | 30 | 30 |
| Frame to cursor, p95 | at most 60 ms | 57 ms | 62 ms |
| of which the camera's own delay | | 44 ms | 44 ms |
| Jitter at rest | at most 2 px | 1.55 px | 0.0 px |
| CPU | | 6% | 8% |
| Parakeet, camera on minus off | at most 20 ms slower | 37 ms faster | 39 ms faster |

Full figures: `docs/vision-measurements.md`.

**Try:** 6.3-6.6, 8.1-8.7.

## 10. Demo script and README (Step 10, 5c567bc)

**Changes:**
- `demo/vision-demo.md` (24 cases) and a "Gesture control" section in the README. Tests check both against
  the code.
- Fixed while writing them: a thumbs up now answers a "close window" question, as the brief says (Step 6
  refused it). Calibration now starts by itself on the first run. A failed head calibration says so plainly
  before the face gestures, and leaves the profile not counted as calibrated.

**Try:** 4.1, 4.4, 7.2.

---

## Still open

- **Your hands-on run of `test-cases.md`.** Nothing with a face or hands in front of the camera was tried on
  purpose yet, beyond my short checks.
- Before calibration, a head resting at about 12° of tilt starts scrolling. Calibrating fixes it for you; a
  higher default is your call.
- Two models (face mesh, gesture classifier) do not run on the CPU with OpenVINO 2025.4, so a PC needs a working
  NPU or GPU for the camera. Not explained yet.
- Frame to cursor p95 is 62 ms with hands on (target 60); 44 ms of it is the camera's own delay.
- Push `vision-lane` to `abhinav` when you are happy with it.

## Files

- New projects: `src/Assistant.Vision.Core` (logic, no Windows calls: flag, settings, pointing, head pointer
  maths, face and hand gesture logic, recording, step-downs), `src/Assistant.Vision` (camera, models, cursor,
  overlay, profile, the lane), `tests/Assistant.Vision.Tests`.
- Data: `data/gestures.yaml` (new), `data/understand.yaml` (`gesture:`).
- Voice: `Program.cs`, `VoiceSession.cs`, `ListenOnce.cs` (new).
- Contract: `contract/contract.schema.json`, `src/Assistant.Contracts/VisionMessages.cs`, `CONTRACT-CHANGES.md`.
- Scripts and tools: `scripts/get-vision-models.ps1`, `tools/vision-check/`, `tools/vision-bench/measure-decode.ps1`.
- Docs: `README.md` (Gesture control), `docs/models.md`, `docs/vision-measurements.md`,
  `docs/requests-for-voicepc.md`, `demo/vision-demo.md`, `tests/vision-fixtures/README.md`.
