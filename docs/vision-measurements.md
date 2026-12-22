# Vision lane measurements (Step 9)

Measured 18 Dec 2026 on this PC (Core Ultra 7 258V, on battery), camera 640 x 360 at 30 fps, shared mode,
`--no-act` (nothing done). The numbers come from `vision.stats` (every 5 s, numbers only), the console's `vision`
command, `vision bench`, and `tools/vision-bench/measure-decode.ps1`. Every limit below is a starting value in
the `gesture:` section of `data/understand.yaml`.

## Against the brief's targets

| What | Target | `--gesture` (face) | `--gesture=all` (face and hands) |
| --- | --- | --- | --- |
| Frames a second | at least 25 | 30.0 | 29.9-30.0 |
| Frame to cursor, p50 | | 52 ms | 54-55 ms |
| Frame to cursor, p95 | at most 60 ms | 57 ms | 62 ms |
| of which the camera's own delay, p50 / p95 | | 40 / 44 ms | 41 / 44 ms |
| Jitter at rest | at most 2 px | 0.68 px since 22 Dec, 1.55 px before (recorded head, replayed) | 0.0 px (live, still seconds) |
| CPU (whole app, share of all cores) | | 5.9% | 7.6-8.5% |
| Parakeet decode, camera on minus off | at most 20 ms slower | 37 ms faster (median, 2 runs) | 39 ms faster (median, 1 run) |

**Frame to cursor** runs from the moment the camera takes a frame (its own clock) to the cursor move. About 40 ms
of it (p95 44 ms) passes before the frame reaches the lane: the camera, its driver and Windows' frame reader.
That share is not the lane's to cut. The lane's own share is about 12 ms (face) and 14 ms (face and hands; the head
pointer now moves before the hand models run, which took the p95 from 66-76 ms to 62 ms). `vision.stats` logs
`camera_delay_p50_ms` and `camera_delay_p95_ms` beside `frame_to_cursor_*` so the two can be told apart.

**Jitter at rest** is the mean frame-to-frame cursor move in each second whose positions stay within
`performance.jitter_rest_px` (25 px), median over those seconds; `vision.stats` logs it as `jitter_px`. Live, the
pointer was mostly busy or giving way to the mouse, so the main figure comes from the head angles of a real
recorded stream (`--gesture-record`, 152 s with a face, 15 of them still) replayed through the pointer's own
1€ filter and mapping (`VisionReplay.Jitter`, test `Jitter_of_a_recorded_stream_when_one_is_named` with
`VISION_STREAM` set): 1.55 px on a 1920 x 1080 screen at steadiness 0.5. The head angles themselves vary by
0.16° (sd) in a still second.

**Head pointer smoothing, 22 Dec 2026.** `jitter_px` counts only seconds that were calm already, so the filters were
compared with other figures on two recordings (tuned on 18 Dec, checked on 21 Dec; 20 s of rest in all; 1920 x 1080,
the default head range, where a degree is 65-77 px). Shake: the cursor's distance from its own 0.5 s average at rest,
rms. Fast lag: behind the head in turns. Small move: the time to 80% of a 40 px move made in 0.3 s, with the recorded noise.
Past the target: after a made-up 600 px turn in 0.3 s.

| Filter | Shake 18 / 21 Dec | Fast lag | Small move | Past the target |
| --- | --- | --- | --- | --- |
| None | 15.7 / 18.4 px | 0 ms | 188 ms | 0 px |
| Before: 1€ (1.0, 0.01) | 2.90 / 3.18 px | 64 / 64 ms | 386 ms | 0 px |
| 1€ alone, best (0.3, 0.1) | 1.88 / 2.04 px | 27 / 23 ms | 419 ms | 0 px |
| Kalman with speed (40, 0.5), then 1€ (0.2, 0.1) | 1.29 / 1.40 px | 70 / 56 ms | 419 ms | 78 px |
| **Now: Kalman, position only (1.0, 0.3), then 1€ (0.2, 0.2)** | 1.52 / 1.64 px | 55 / 50 ms | 419 ms | 0 px |
| Now, `steadiness` 0.6 | 1.22 / 1.25 px | 61 / 57 ms | 485 ms | 0 px |
| Now, `steadiness` 0.7 | 0.98 / 1.01 px | 69 / 65 ms | 617 ms | 0 px |

**Parakeet.** `measure-decode.ps1` speaks the 23 lines of the old voice demo with Windows' own text-to-speech
(offline), replays them with the camera off and on (`--wav`, `--no-act`), and compares each utterance's
`timings_ms.decode`. With `--gesture`, two runs each: median 463 ms camera off, 369 ms camera on; per utterance on
minus off, median -37 ms, mean -83 ms. With `--gesture=all`, one run each: 456 ms off, 402 ms on; per
utterance median -39 ms, mean -49 ms. The camera does not slow Parakeet down here; it seems to keep the
processor in a faster state. One utterance's decode varies a lot (sd 120-180 ms) and shifts with the power state
(about 460 ms for 1 s of speech on battery, 335 ms in 2200 earlier utterances), which matters for the live check
below.

## Models on each device (`vision bench`)

`vision bench` (with `--gesture`) compiles every model on NPU, GPU and CPU in turn and runs each 100 times on
blank input after 5 warm-up runs, while the camera keeps running. Median (p95) ms:

| Model | NPU | GPU | CPU |
| --- | --- | --- | --- |
| face_detector | 0.70 (0.93) | 0.51 (1.14) | 0.90 (2.01) |
| face_landmarks_detector | 1.92 (2.44) | 0.27 (0.88) | does not run |
| face_blendshapes | 1.87 (2.67) | 0.64 (1.69) | 0.83 (1.91) |
| hand_detector | 1.81 (2.48) | 1.10 (5.32) | 9.18 (15.39) |
| hand_landmarks_detector | 0.96 (2.27) | 0.94 (1.68) | 7.54 (12.93) |
| gesture_embedder | 0.48 (2.36) | 0.32 (0.81) | 0.05 (0.05) |
| canned_gesture_classifier | 0.39 (0.62) | 0.01 (0.02) | does not run |
| a frame, face + hands | 4.49 + 3.64 | 1.42 + 2.37 | |

In the lane itself (every model on the NPU, real frames) the face takes about 6.5 ms a frame and the hands about
5-6 ms. The GPU is faster per run but the NPU is the default: it leaves the GPU to the screen and to the speech
side, and the frame rate is held by the camera, not the models. Two models do not run on the CPU at all
(OpenVINO 2025.4; see the correction in `docs/models.md`), so the CPU is no fallback for the face: a PC needs a
working NPU or GPU for the camera. Three runs agreed to within about 0.5 ms (the table is the first).

## Step-downs

Each stats period (5 s) the lane checks two things:

- **The lane is the bottleneck:** fewer than `performance.target_fps` (25) frames a second, counting the frames
  it leaves out on purpose, while camera frames were dropped waiting for it. A camera slowed by dim light
  (no frames dropped) is not the lane's to fix.
- **Parakeet is clearly slower:** the median of the last `performance.decode_window` (8) utterances decoded
  with the camera on, against the camera-off line, is above `decode_slowdown_ms` (20) by more than its own
  noise (1.25 sd / sqrt 8). The line is `decode_base_ms` (240) + `decode_ms_per_audio_s` (100) a second of
  audio, moved by the median of the utterances decoded with the camera off in this run, and it is acted on only
  once there are 8 of those. The stored line alone cannot be trusted: on battery today the PC decoded about
  120 ms slower than the 2200 earlier utterances, camera or not, and a run of `measure-decode.ps1` with hands on
  stepped down twice ("Parakeet 129 ms slower") while the camera was in fact making Parakeet 39 ms faster.
  Without a camera-off measurement in the run, `decode_slowdown_ms` in `vision.stats` and `vision` is shown but
  not acted on; `measure-decode.ps1` is the check against the brief's 20 ms. Without the noise margin, ordinary
  decode noise would step the lane down about half the time.

Either one steps down one level: **1**, frames at `performance.speech_fps` (15) while someone speaks; **2**, also
blendshapes every other frame (the last scores kept between); **3**, also hand gestures off (`--gesture=all`
only). After a step the decode window starts again, so each step is judged on decodes made after it.
`performance.step_up_after_s` (60) without either steps back up one level. Each change is logged
(`vision.session` change and `vision.stats` `step_down`) and said on the console. The period that sees the
camera open (the models' first frames) is not judged.

Seen live: running `vision bench` beside the camera took the frames to 12.7 a second, the lane stepped down to
1, and stepped back up 60 s after the bench ended.

## The camera goes off by itself

With no face for `camera.idle_off_minutes` (5), the camera closes and the bar says: "Camera off: no face for 5
minutes. Say "camera on" to bring it back." The models stay loaded.

## Gestures give way to the keyboard and the mouse

A live run with `--gesture=all` while the PC was in use showed hands on the keyboard and the mouse read as
pinches (10 pinch clicks in 70 s, and one press blocked by Block 10 because a key was held), and a head resting
at a tilt read as `tilt_left`. Since Step 9, no face gesture fires within `face.quiet_after_input_ms` (1000) and
no hand gesture within `hands.quiet_after_input_ms` (1500) of the user's own key, mouse button or mouse move
(reason `user_input`). Input while Block 10 acts, and the head pointer's own moves, do not count; a drag already
held is still let go. Only the time of the input is kept: no key and no position.

That run also showed gesture actions running under `--no-act`: the speech side honoured it, the vision side did
not. Since Step 9, `--no-act` holds every gesture action back ("(--no-act: not done)") as it does speech.

Not changed (the user's call): with the default ranges (before "calibrate"), a head resting at about 12° of
tilt starts `tilt_left` / `tilt_right` scrolling. Calibration sets the user's own range.
