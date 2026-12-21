# Gesture control demo (vision lane)

Twenty-four cases, in the brief's order: the mouse first (`--gesture=mouse`), then head and face
(`--gesture`), then hands (`--gesture=all`, the same as `--gesture` since 21 Dec 2026; `--gesture=face` leaves the
hands out). Each has the app, what to do or say, what should happen, and the
log line to check.

**Start** (from the top of the repository; add `--hands-free` to talk without holding Right Shift):

```powershell
dotnet run --project src/Assistant.Voice -- --gesture=mouse
```

With `--gesture` and `--gesture=all`, the start line says `Camera on. No images are saved.` and where the
vision log is. The vision log is `demo/output/vision/<session>.jsonl`: numbers, ids and control names only;
no images, no words. Intents and results from pointing and gestures are in it too. The utterance log
(`logs/voice-log.jsonl`) is as before. The console's `vision` command shows frames a second, the models'
devices, frame-to-cursor times, the pointer and the gestures' state. Typing `vision <command>` does what
saying the command does (`vision calibrate`, `vision camera off`), with no microphone.

Before the camera cases, run `scripts\get-vision-models.ps1` once (see the README's "Gesture control").
Sit about an arm's length from the camera, face lit from the front.

## Mouse (`--gesture=mouse`)

| # | App | Do or say | Expected | Log line to check |
| --- | --- | --- | --- | --- |
| 1 | Notepad | Rest the mouse on the File menu, say "click this" | The File menu opens. Console: `Vision: "this": the File menu item (1.00 of N mouse samples)` | `vision.deixis` with `"word":"this"`, `"pointer_source":"mouse"`, `"choice":"control"`, `"choice_name":"File"`, `"why":"majority"`, `intent_id`; then `intent` (`"source":"speech+pointer"`) and `action.result` `"status":"done"` |
| 2 | File Explorer | Rest on a file, "open this"; then "right click this" | The file opens (a double click); then its context menu opens | `vision.deixis` `"choice":"control"`; `intent` `"action":"click_point"` with `"clicks":2`, then with `"button":"right"` |
| 3 | Word | Rest on Bold, "click this" | Bold toggles | `vision.deixis` `"choice_name":"Bold"`; `intent` `"action":"toggle"` |
| 4 | Desktop | Rest on an empty part of the desktop, "click this" | Island: `Nothing named there. Say "click here" to click the spot.` Nothing is clicked | `vision.deixis` `"choice":"none"`, `"why":"nothing_named"`, no `intent_id`; no `intent` line |
| 5 | Word | Move across Bold and Italic while saying "click this" | It asks: `The Bold button or the Italic button?` Say "bold" or "italic" | `vision.deixis` `"choice":"ask"`, `"why":"no_majority"`, two `candidates`; `intent` `"kind":"clarify"`, `"action":"ask_user"` |
| 6 | Any app | Rest on a button, "what is this" | Its name and kind are shown and said | `vision.deixis` `"choice":"control"`; `intent` `"action":"describe"` |
| 7 | Mail app or web page with Send | Rest on Send, "click this" | Block 9 asks first (Island: Yes / No); nothing is sent until a spoken yes | `action.result` `"status":"needs_confirm"`, `say.args.reason` `"risky_control"` |

## Head and face (`--gesture`)

```powershell
dotnet run --project src/Assistant.Voice -- --gesture
```

| # | App | Do or say | Expected | Log line to check |
| --- | --- | --- | --- | --- |
| 8 | Any | First run on this PC (no profile yet): calibration starts by itself. Look at each blue dot until its ring is full: centre, then the four corners | `Head calibrated. The pointer follows your head.`, then the face gestures (rest, then make each, as the middle of the screen says). Afterwards, turning the head reaches all four corners. The profile is saved encrypted (DPAPI) in `%LOCALAPPDATA%\VoiceAccess\vision-profile.dat`; "calibrate" does it again | `vision.session` `"event":"change"` with `"why":"first run: calibrate"`, then `"why":"calibrated"` and `"why":"gestures calibrated"` |
| 9 | Notepad | Look at the Edit menu, then raise your eyebrows | The outline snaps to Edit; the label `Click` shows by the pointer; the menu opens | `vision.gesture` `"gesture":"raise_eyebrows"`, `"outcome":"fired"`, `"action":"click"`, `intent_id`; `intent` `"source":"vision.gesture"`, `"action":"click_point"` |
| 10 | Settings | Move between neighbouring toggles | The outline does not flicker between them (it changes only when another is clearly nearer); a click toggles the outlined one | `vision.gesture` `"fired"` and `action.result` `"done"`; the target in `intent` is the outlined toggle |
| 11 | Any | Hold the head still for 10 s | The pointer moves less than 2 px | `vision.stats` `"jitter_px"` at most 2 |
| 12 | Any | Look at a button and say "click this" | It is clicked | `vision.deixis` `"pointer_source":"head"`, `"choice":"control"`; `action.result` `"done"` |
| 13 | Any | Open the mouth wide without a sound; move the head; do it again | The pointer pauses (label `Pointer`); it resumes from where you look now | `vision.gesture` `"gesture":"open_mouth"`, `"action":"toggle_pointer"`, `"fired"` twice; no `intent` (the lane does it itself) |
| 14 | Edge | Tilt the head to your right; then hold it level | The page scrolls down, again every 0.4 s while tilted; it stops when level | `vision.gesture` `"gesture":"tilt_right"`, `"action":"scroll_down"`, `"fired"` each 0.4 s; `intent` `"action":"scroll_point"` |
| 15 | Explorer or Edge | Pull the mouth to your left | The context menu at the pointer | `vision.gesture` `"gesture":"mouth_left"`, `"action":"right_click"`; `intent` `"button":"right"` |
| 16 | Any | Smile, then say something | Island: `Listening for one sentence.`; the next sentence is heard without the talk key | `vision.gesture` `"gesture":"smile"`, `"action":"listen"`; `intent` `"action":"set_mode"`, `"mode":"listening"` |
| 17 | Notepad | Dictate for 2 minutes, talking and making normal faces | No gesture fires | `vision.gesture` lines, if any, are `"outcome":"suppressed"`, `"reason":"speaking"` (no `"fired"`) |
| 18 | Any | "camera off"; then "camera on" | The camera light goes off and vision events stop; then `Camera on. No images are saved.` and they start again | `vision.session` `"why":"voice: camera_off"`; `vision.stats` `"fps":0`; then `"why":"voice: camera_on"` |
| 19 | Any, **without** `--gesture` | "camera on" | Island: `Gestures are off. Start with --gesture.` Nothing else changes: no camera, no models, no vision log, all tests green | `logs/voice-log.jsonl`: that utterance's line has `"vision_command":"camera_on"` and `"gesture_off":true`; no file in `demo/output/vision/` |
| 20 | Any | Leave the camera's view for 5 minutes | `Camera off: no face for 5 minutes. Say "camera on" to bring it back.` | `vision.session` `"why":"camera closed (no face for 5 minutes)"` |

## Hands (`--gesture=all`)

```powershell
dotnet run --project src/Assistant.Voice -- --gesture=all
```

| # | App | Do or say | Expected | Log line to check |
| --- | --- | --- | --- | --- |
| 21 | Edge | Turn the head to a long page, then point one finger up and down | The page under the pointer scrolls up and down; folding the finger stops it | `vision.gesture` `"gesture":"two_finger_scroll"`, `"action":"scroll_up"`, `"fired"`; `intent` `"action":"scroll_point"` |
| 22 | Notepad | "close window"; when Block 9 asks, thumbs up | It closes | `vision.gesture` `"gesture":"thumbs_up"`, `"action":"yes"`, `"fired"`; the `close_window` result `"done"` |
| 23 | Mail app or web page | Rest on Send, "click this"; when Block 9 asks, thumbs up | `Say yes for this one.` Nothing is sent; a spoken yes sends it | `vision.gesture` `"gesture":"thumbs_up"`, `"outcome":"suppressed"`, `"reason":"risky_question"` |
| 24 | Notepad | Turn the head to the Edit menu, then blink twice quickly | The menu opens; one ordinary blink does nothing | `vision.gesture` `"gesture":"double_blink"`, `"action":"click"`, `"fired"`; `intent` `"action":"click_point"` |

## Notes

- Gestures wait 1 s (face) and 1.5 s (hands) after you type or use the mouse yourself, and while anyone is
  speaking (face): a gesture made then shows as `"outcome":"suppressed"` with `"reason":"user_input"` or
  `"speaking"`.
- `--no-act` shows what a gesture would do (`(--no-act: not done)`) and does nothing.
- `--gesture-record` also writes the numbers-only frame stream (head angles, face and hand scores) to
  `demo/output/vision/<session>-stream.jsonl`, for replaying a case in the tests
  (`tests/vision-fixtures/README.md`). Do not commit a stream of a real face.
- The measured frame rate, latencies and per-model times are in `docs/vision-measurements.md`.
