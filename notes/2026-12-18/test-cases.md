# Test cases: gesture control (vision lane), 18 Dec 2026

Branch `vision-lane`, Steps 1-10 (`5c567bc`). Hands-on tests in the order the lane builds up: first that
nothing changed without the flag, then the mouse, the camera, the head pointer, face gestures, hands,
safety, speed, and privacy. Each case says what to do, what should happen, and how to check it. Write
**P** (pass) or **F** (fail, with what you saw) in the last column.

The shorter demo for showing it to someone is `demo/vision-demo.md` (24 cases). This file covers more,
including the fixes made today (`--no-act`, typing and pinches, thumbs up on close window, first-run
calibration).

## 0. Before you start

| # | Do | Expected |
| --- | --- | --- |
| 0.1 | Quit every running voice console (`quit`, or the bar's X). Then `git switch vision-lane` | A running console locks its files, so a new start would run the old build |
| 0.2 | Download the vision models once: `powershell -ExecutionPolicy Bypass -File scripts\get-vision-models.ps1` | 3 bundles checked by SHA-256; 7 `.tflite` files in `models\vision\` |
| 0.3 | Run the automated tests: `& "$env:USERPROFILE\.dotnet\dotnet.exe" test Assistant.slnx -m:1` | Vision 207, Act 567, Voice 355, VoicePc 166 (2 skipped), Understand 1635: all pass. On battery, `Formatting_a_dictation_takes_well_under_a_millisecond` sometimes fails at 1.1-2.9 ms; it passes when run again |
| 0.4 | To test the first run (case 4.1), set your head profile aside: `Rename-Item "$env:LOCALAPPDATA\VoiceAccess\vision-profile.dat" vision-profile.bak` (only if it exists) | The next `--gesture` start counts as the first run |
| 0.5 | Have ready: Notepad, File Explorer with a test folder `C:\temp\gesture-test` holding a file `a.txt` and an empty folder `inbox`, Word, Settings, Edge with a long page, and a mail draft **addressed to yourself** (it has a Send button) | |

**Starting it.** Everything after the script name goes to the app:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\run.ps1 --gesture
```

Hold **Right Shift** while you speak (or add `--hands-free`). Type `vision` in the console at any time for
the lane's state. Type `quit` to stop.

**Reading the vision log.** Each start writes a new log, `demo\output\vision\<session>.jsonl`. Run these two
lines in a second PowerShell window after each start, then `Show-VisionLog vision.gesture` (or another
type) to see the last lines of that type:

```powershell
$log = (Get-ChildItem demo\output\vision\*.jsonl -Exclude *-stream.jsonl | Sort-Object LastWriteTime)[-1].FullName
function Show-VisionLog($type, $n = 5) { Select-String -Path $log -Pattern "`"type`":`"$type`"" | Select-Object -Last $n | ForEach-Object { $_.Line } }
```

Types: `vision.session` (start, changes, end), `vision.stats` (every 5 s), `vision.deixis` ("click this"),
`vision.gesture` (each gesture, fired or held back), `intent` and `action.result` (what pointing and gestures
asked Blocks 9 and 10 to do).

**Stopping the head pointer quickly:** say "pointer off", open your mouth wide without a sound, press
**Ctrl+Alt+X** (camera off), or type `quit`.

---

## 1. Without `--gesture`: nothing changed

Start: `powershell -ExecutionPolicy Bypass -File scripts\run.ps1`

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 1.1 | Look at the start lines | No line about Vision or the camera; the camera light stays off | Console | |
| 1.2 | Say "open notepad", dictate a sentence, say "select all" and "bold" in Word | Everything works as yesterday | Console, the bar | |
| 1.3 | Say "camera on" | Bar: `Gestures are off. Start with --gesture.` Nothing else happens | `logs\voice-log.jsonl`, last line: `"vision_command":"camera_on"`, `"gesture_off":true` | |
| 1.4 | Say "click this" with the mouse on a button | Handled as before the vision lane (it is not pointing here) | Console | |
| 1.5 | Type `vision` in the console | `Gestures are off. Start with --gesture.` | Console | |
| 1.6 | Quit; compare `demo\output\vision\` with before the start | No new file | `Get-ChildItem demo\output\vision \| Sort-Object LastWriteTime \| Select-Object -Last 2` | |

## 2. Point with the mouse and speak (`--gesture=mouse`)

Start: `... scripts\run.ps1 --gesture=mouse`. No camera, no models.

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 2.1 | Look at the start lines | `Vision lane (--gesture=mouse)` and the log path; no `Camera on` line; the camera light stays off | Console | |
| 2.2 | Notepad: rest the mouse on File, say "click this" | The File menu opens. Console: `Vision: "this": the File menu item (... mouse samples)` | `Show-VisionLog vision.deixis 1`: `"pointer_source":"mouse"`, `"choice":"control"`, `"choice_name":"File"`, `"why":"majority"` | |
| 2.3 | Explorer, test folder: rest on `a.txt`, "open this" | It opens (a double click) | `Show-VisionLog intent 1`: `"action":"click_point"`, `"clicks":2` | |
| 2.4 | Rest on `a.txt`, "right click this" | Its context menu opens | `intent` with `"button":"right"` | |
| 2.5 | Word: rest on Bold, "click this" | Bold toggles | `intent` `"action":"toggle"` | |
| 2.6 | Rest on empty desktop, "click this" | Bar: `Nothing named there. Say "click here" to click the spot.` Nothing is clicked | `vision.deixis` `"choice":"none"`, `"why":"nothing_named"`; no new `intent` | |
| 2.7 | Same spot, "click here" | The spot itself is clicked | `intent` `"action":"click_point"` with x, y | |
| 2.8 | Word: sweep the mouse across Bold and Italic while saying "click this" | Asks `The Bold button or the Italic button?`; answer "italic" | `vision.deixis` `"choice":"ask"`, `"why":"no_majority"`; `intent` `"kind":"clarify"`, `"action":"ask_user"` | |
| 2.9 | Rest on any button, "what is this" | Its name and kind shown (and said) | `intent` `"action":"describe"` | |
| 2.10 | Edge: rest on the page, "scroll down here", then "scroll up here" | The page under the mouse scrolls | `intent` `"action":"scroll_point"` | |
| 2.11 | Explorer: rest on `a.txt`, say "drag this to here" while moving onto `inbox` (say "this" on the file, "here" on the folder) | `a.txt` moves into `inbox` (move it back afterwards) | three `intent` lines: `pointer_down`, `pointer_move`, `pointer_up` | |
| 2.12 | Two tabs in Edge: rest on a tab, "close that" | Block 9 asks; say "yes": that tab closes | `action.result` `"status":"needs_confirm"`, then `"done"` | |
| 2.13 | Mail draft to yourself: rest on Send, "click this" | Block 9 asks first. **Say "no".** Nothing is sent | `action.result` `"status":"needs_confirm"` with `"reason":"risky_control"` | |
| 2.14 | Say "camera on" | `No camera with --gesture=mouse: start with --gesture to use it.` | Console | |

## 3. The camera (`--gesture`)

Start: `... scripts\run.ps1 --gesture`

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 3.1 | Look at the start lines | `Camera on. No images are saved.`, the log path, the vision commands. The camera light comes on. If it is the first run, case 4.1 starts | Console | |
| 3.2 | After 30 s, type `vision` | Camera on (front, shared 640x360 at 30 fps); about 30 frames a second, 0 dropped; CPU under 10%; models on NPU with ms each; frame to cursor p50 about 52 ms, p95 under about 60 ms, of which the camera's own delay about 40/44 ms | Console | |
| 3.3 | Say "camera off" | Camera light off within a second; the pointer stops; `vision` shows camera off | `Show-VisionLog vision.session 2`: `"why":"voice: camera_off"` and `camera closed (voice: camera_off)`; `vision.stats` `"fps":0` | |
| 3.4 | Say "camera on" | `Camera on. No images are saved.`; light on; pointer follows again | `vision.session` `camera opened (voice: camera_on)` | |
| 3.5 | Press **Ctrl+Alt+X** twice | Camera off, then on | `vision.session` `"why":"hotkey"` | |
| 3.6 | Optional: open the Windows Camera app or a Teams call first, then start with `--gesture` | Both keep working (`shared` in `vision`) | Console | |
| 3.7 | Optional: turn off camera access for desktop apps (Settings, Privacy and security, Camera), start with `--gesture`; turn it back on after | `The camera is off: Windows does not let this app use the camera (...). The mouse still points.` Voice still works | `vision.session` `"why":"camera failed"` | |

## 4. Calibration and the head pointer (`--gesture`)

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 4.1 | First run (profile set aside in 0.4): start with `--gesture` | `First run: Calibration: look at each blue dot until its ring is full: the centre, then the four corners.` Look at each dot until its ring fills. Then `Head calibrated. The pointer follows your head. Now the face gestures, 2 times each...`: rest, then make each gesture as the middle of the screen says | `Show-VisionLog vision.session 5`: `first run: calibrate`, `calibrated`, `gestures calibrated` | |
| 4.2 | Quit and start again | No calibration this time; `vision` shows `Pointer: on, absolute, calibrated` | Console | |
| 4.3 | Turn the head to each corner of the screen | The pointer reaches all four corners and the edges | By eye | |
| 4.4 | Say "calibrate" and **don't** turn your head during it | `Head calibration did not work: the head turned less than 4 degrees towards a corner. Now the face gestures, ... Afterwards, say "calibrate" to try the head again.` | `vision.session` `calibration failed` | |
| 4.5 | Say "calibrate" and do it properly | Works again; the old profile is replaced | `vision.session` `calibrated` | |
| 4.6 | Hold your head still for 10 s, then type `vision` | The pointer stays put; `jitter at rest` at most 2 px | Console line `Step-down ...; jitter at rest X px`; or `Show-VisionLog vision.stats 1`: `"jitter_px"` | |
| 4.7 | Notepad: look towards the Edit menu | A blue outline snaps to Edit before the pointer is exactly on it | By eye | |
| 4.8 | Settings: move slowly across a row of neighbouring toggles | The outline moves from one to the next without flickering back and forth | By eye | |
| 4.9 | Move the mouse by hand while the head pointer runs | The head lets go of the cursor; 1 s after the mouse stops, the head takes it back | By eye | |
| 4.10 | Say "pointer off", turn your head, then "pointer on" | Paused, then `Pointer on, from where you look now.` (your current pose is the new centre) | `vision.session` `voice: pointer_off`, `voice: pointer_on` | |
| 4.11 | Look off-centre and say "recenter" | `Recentred: where you look now is the middle.` and the pointer goes to the middle | Console | |
| 4.12 | Say "dwell on"; rest the pointer on a button and keep still | A ring fills in about 1 s, then the button is clicked once; not again until you leave it. Then "dwell off" | `vision.gesture` `"gesture":"dwell"`; `intent` `click_point` | |
| 4.13 | Look at a button and say "click this" | It is clicked | `vision.deixis` `"pointer_source":"head"`, `"choice":"control"`; `action.result` `"done"` | |
| 4.14 | Optional: in `data\understand.yaml` set `gesture: pointer: mode: joystick`, restart | Head turned past the dead zone moves the pointer at a speed; centred: it stays. Set back to `absolute` | By eye | |

## 5. Face gestures (`--gesture`, after calibration)

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 5.1 | Notepad: look at Edit, raise your eyebrows | Label `Click` by the pointer; the Edit menu opens | `vision.gesture` `"gesture":"raise_eyebrows"`, `"outcome":"fired"`, `"action":"click"`, `intent_id`; `intent` `"source":"vision.gesture"` | |
| 5.2 | Explorer: on `a.txt`, pull your mouth to your left | Its context menu | `"gesture":"mouth_left"`, `"action":"right_click"` | |
| 5.3 | On `a.txt`, pull your mouth to your right | It opens (double click) | `"gesture":"mouth_right"`, `"action":"double_click"` | |
| 5.4 | Open your mouth wide without a sound; turn your head; again | Label `Pointer`; the pointer pauses, then resumes from where you look | `"gesture":"open_mouth"`, `"action":"toggle_pointer"`; no `intent` | |
| 5.5 | Smile, then say a sentence without the talk key | `Listening for one sentence.`; that sentence is heard; then listening stops again | `"gesture":"smile"`, `"action":"listen"`; `intent` `"action":"set_mode"` | |
| 5.6 | Edge, long page: tilt your head to your right and hold; then level | Scrolls down every 0.4 s while tilted; stops when level | `"gesture":"tilt_right"`, `"action":"scroll_down"`, several `fired` | |
| 5.7 | Tilt to your left | Scrolls up | `"gesture":"tilt_left"`, `"action":"scroll_up"` | |
| 5.8 | Raise your eyebrows twice quickly (within 0.8 s) | Only one click | second one `"outcome":"suppressed"`, `"reason":"refractory"` | |
| 5.9 | Say "gestures off"; raise your eyebrows; "gestures on" | Nothing while off | `"reason":"gestures_off"` | |
| 5.10 | Turn your face well away (more than 30°) and raise your eyebrows | Nothing | `"reason":"face_turned_away"` | |
| 5.11 | Ask someone to sit beside you; raise your eyebrows | Nothing while two faces are in view | `"reason":"two_faces"` | |
| 5.12 | Raise your eyebrows with no control near the pointer while moving the head | Nothing (no target and the pointer was moving) | `"reason":"no_target"` | |

## 6. Speech first, typing first, `--no-act` (today's fixes)

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 6.1 | Hold Right Shift and talk while raising your eyebrows | No click | `vision.gesture` `"outcome":"suppressed"`, `"reason":"speaking"` | |
| 6.2 | Notepad: dictate for 2 minutes, talking normally and making ordinary faces | No gesture fires | `Show-VisionLog vision.gesture 20`: no `"fired"` during the dictation | |
| 6.3 | Type in Notepad and raise your eyebrows while typing (or within a second of the last key) | No click | `"reason":"user_input"` | |
| 6.4 | Restart with `--gesture=all`. Type normally in Notepad for 1 minute, hands on the keyboard in view of the camera | No click, no drag, no scroll | Any `vision.gesture` lines for pinch show `"reason":"user_input"`; no `intent` lines | |
| 6.5 | Use the mouse by hand for a minute (click around a folder) | No gesture acts while you use it | As 6.4 | |
| 6.6 | Restart with `--gesture=all --no-act`; make each gesture (eyebrows, pinch, palm) | The console says what each would do, ending `(--no-act: not done)`; nothing is clicked | `Show-VisionLog intent`: nothing; `Show-VisionLog action.result`: nothing | |

## 7. Hand gestures (`--gesture=all`)

Start: `... scripts\run.ps1 --gesture=all`. Keep your face in view too.

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 7.1 | Notepad: dictate a long passage; while it is being typed, show an open palm to the camera for about half a second | Typing stops | `"gesture":"open_palm"`, `"action":"stop"`, `"fired"`; `intent` `"action":"stop"` | |
| 7.2 | Notepad with no unsaved text: say "close window"; when the bar asks, thumbs up | It closes (fixed today: Step 6 refused this) | `"gesture":"thumbs_up"`, `"action":"yes"`, `"fired"`; then the `close_window` result `"done"` | |
| 7.3 | Say "close window" again; thumbs down | The question is cancelled; nothing closes | `"gesture":"thumbs_down"`, `"action":"no"` | |
| 7.4 | Thumbs up with no question waiting | Nothing happens | `"outcome":"suppressed"`, `"reason":"no_question"` | |
| 7.5 | Mail draft to yourself: rest on Send, "click this"; when asked, thumbs up | `Say yes for this one.` Nothing is sent. **Say "no".** | `"gesture":"thumbs_up"`, `"reason":"risky_question"` | |
| 7.6 | Look at a button and pinch (thumb to index finger, release within about half a second) | It is clicked | `"gesture":"pinch"`, `"action":"click"`; `intent` `click_point` | |
| 7.7 | Explorer: look at `a.txt`, pinch and hold (more than 0.6 s), turn your head to `inbox`, open your hand | `a.txt` moves into `inbox` (move it back afterwards) | `"action":"drag_start"`, then `"drag_end"`; `intent` `pointer_down`, `pointer_up` | |
| 7.8 | Pinch and hold, then take your hand out of view | The mouse button is let go (no stuck button) | `"action":"drag_end"` | |
| 7.9 | Pinch and hold, then say "camera off" | The button is let go | `pointer_up` | |
| 7.10 | Hide your face (only the hand in view) and pinch | Nothing | `"reason":"no_face"` | |

## 8. Speed and step-downs (`--gesture`, `--gesture=all`)

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 8.1 | With `--gesture`, type `vision bench` | In about 15-30 s a table: each model's median ms on NPU, GPU and CPU. `face_landmarks_detector` and `canned_gesture_classifier` say they do not run on CPU (known: OpenVINO 2025.4) | Console | |
| 8.2 | During 8.1, watch the console | The bench slows the camera's frames, so the lane steps down: `Vision: step down to 1 (fewer frames while speaking): N frames a second (under 25), M dropped.`; about 60 s after the bench: `step up to 0 (full rate)` | `vision.stats` `"step_down":1`, then `0` | |
| 8.3 | With `--gesture=all`, after 30 s type `vision` | About 30 frames a second; frame to cursor p95 about 62 ms; CPU under 10% | Console | |
| 8.4 | Say at least 8 sentences, then type `vision` | The Step-down line shows `Parakeet +N ms with the camera (median of 8; ... from the stored line: shown, not acted on ...)`. No step-down comes from it | Console | |
| 8.5 | Parakeet with the camera off and on (about 8 minutes; no microphone needed; the camera runs during it): `powershell -ExecutionPolicy Bypass -File tools\vision-bench\measure-decode.ps1 -Runs 2` | Last line: per utterance, on minus off, median at most 20 ms (today: 37 ms faster) | Console | |
| 8.6 | Optional: set `gesture: camera: idle_off_minutes: 1` in `data\understand.yaml`, restart, leave the camera's view for a minute | `Camera off: no face for 1 minutes. Say "camera on" to bring it back.`; light off. Set it back to 5 | `vision.session` `camera closed (no face for 1 minutes)` | |
| 8.7 | Leave for 5 minutes (default) | As 8.6 with 5 minutes | As 8.6 | |

## 9. Privacy

| # | Do | Expected | How to check | Result |
| --- | --- | --- | --- | --- |
| 9.1 | After a camera session, look for image files written today | None | `Get-ChildItem -Recurse demo\output, logs -Include *.png,*.jpg,*.jpeg,*.bmp,*.raw \| Where-Object LastWriteTime -gt (Get-Date).Date` gives nothing | |
| 9.2 | Say a few sentences and "click this", then look at the vision log | Numbers, ids and control names only: none of the words you said, no landmarks, no images | Pick a word you said: `Select-String -Path $log -Pattern '<that word>','landmark'` gives nothing | |
| 9.3 | Start with `--gesture --gesture-record`, make a few gestures, quit | `demo\output\vision\<session>-stream.jsonl`, one line per frame: head angles, 52 blendshape scores, hand scores; no landmarks | `Get-Content <stream> -TotalCount 1` | |
| 9.4 | Look at the profile file | Not readable text (DPAPI) | `Get-Content "$env:LOCALAPPDATA\VoiceAccess\vision-profile.dat" -TotalCount 1` shows unreadable characters | |
| 9.5 | Check the network while the camera runs | The lane sends nothing anywhere | Resource Monitor, Network tab: no traffic from `Assistant.Voice` | |

## 10. Replay tests from a recording (for development)

| # | Do | Expected | Result |
| --- | --- | --- | --- |
| 10.1 | Record as in 9.3, making one of each face gesture slowly. Copy the stream into `tests\vision-fixtures\` and run `$env:VISION_ACCEPT = "1"; & "$env:USERPROFILE\.dotnet\dotnet.exe" test tests/Assistant.Vision.Tests --filter "FullyQualifiedName~Step8Tests"; Remove-Item Env:VISION_ACCEPT` | `tests\vision-fixtures\expected-events.jsonl` lists the gestures you made, in order | |
| 10.2 | Run the same test without `VISION_ACCEPT` | It passes (the replay gives the same events) | |
| 10.3 | Jitter of your recording: `$env:VISION_STREAM = "<full path of the stream>"; & "$env:USERPROFILE\.dotnet\dotnet.exe" test tests/Assistant.Vision.Tests --filter "FullyQualifiedName~when_one_is_named"; Remove-Item Env:VISION_STREAM` | `<stream>.jitter.txt` next to the stream: jitter at rest at most 2 px | |
| 10.4 | Afterwards, remove your stream and reset `expected-events.jsonl` (`git checkout tests/vision-fixtures/expected-events.jsonl`) | Your face's numbers are not committed | |

## Known, not bugs

- Before calibration, a head resting at about 12° of tilt starts tilt-scroll. Calibrate first.
- The CPU cannot run two of the models, so a PC needs a working NPU or GPU for the camera.
- With hands on, frame to cursor p95 is about 62 ms (target 60); about 44 ms of it is the camera's own delay.
- Parakeet's decode time moves with the power state, so the live check only shows it unless the camera was
  off for 8 utterances in the same run.
