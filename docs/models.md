# Vision lane models (gesture control, `--gesture`)

Only `--gesture` and `--gesture=all` load these; `--gesture=mouse` and a start without the flag load none.
`scripts\get-vision-models.ps1` downloads them from Google's MediaPipe model bucket
(`storage.googleapis.com/mediapipe-models`, float16, version 1), checks every file against a pinned SHA-256, and
puts them in `models\vision\` (git-ignored, like the speech models). The lane loads the `.tflite` files with
OpenVINO in this process (OpenVINO reads TensorFlow Lite directly); the `.task` bundles are kept for
`tools\vision-check` (MediaPipe's Python package loads them).

| File | From | What it does | Input | Licence |
| --- | --- | --- | --- | --- |
| `face_detector.tflite` | `face_landmarker.task` | BlazeFace short range: finds faces | 128 x 128 RGB, -1..1 | Apache 2.0 |
| `face_landmarks_detector.tflite` | `face_landmarker.task` | Face Mesh V2: 478 landmarks and face presence | 256 x 256 RGB, 0..1 | Apache 2.0 |
| `face_blendshapes.tflite` | `face_landmarker.task` | Blendshape V2: 52 scores from 146 landmarks | 146 x 2 pixels | Apache 2.0 |
| `hand_detector.tflite` | `hand_landmarker.task` | palm detector (`--gesture=all`) | 192 x 192 RGB, 0..1 | Apache 2.0 |
| `hand_landmarks_detector.tflite` | `hand_landmarker.task` | hand landmarks (21), presence, handedness, world landmarks | 224 x 224 RGB, 0..1 | Apache 2.0 |
| `gesture_embedder.tflite` | `gesture_recognizer.task` | gesture embedding from the landmarks | 21 x 3, 1, 21 x 3 | Apache 2.0 |
| `canned_gesture_classifier.tflite` | `gesture_recognizer.task` | 8 gestures: None, Closed_Fist, Open_Palm, Pointing_Up, Thumb_Down, Thumb_Up, Victory, ILoveYou | 128 | Apache 2.0 |

**Licences** (checked 18 Dec 2026): every model is Apache 2.0, as stated by the model cards for
BlazeFace (short range), Face Mesh V2, Blendshape V2, Hand Tracking (Lite/Full) with Fairness and Hand Gesture
Classification. The cards as read are Google's, republished with the models at huggingface.co/litert-community
(MediaPipe-FaceDetector-BlazeFace-Short-Range, MediaPipe-FaceLandmarker, MediaPipe-HandLandmarker-Full,
MediaPipe-GestureRecognizer), each tagged `apache-2.0` and citing Google's original model-card PDFs. No model
is under another licence. The bucket the script downloads from carries no licence text of its own.

**Two palm detectors.** `hand_landmarker.task` and the copy of it inside `gesture_recognizer.task` hold palm
detectors of the same size with different bytes. The lane uses the one from `hand_landmarker.task`; the
script pins both bundles and every file it keeps.

**Devices.** Each model compiles on the first of `gesture.models.devices` (NPU, GPU, CPU) that compiles it and runs
it once; the compiled model is cached in `gesture.models.cache_folder`. Measured on this PC (Core Ultra 7 258V, 18
Dec 2026), ms per inference: NPU 0.6-2.7, GPU 0.01-1.0, CPU 0.01-2.9. The face mesh and the classifier have an
open batch size, fixed to 1 before compiling.

**Correction (Step 9).** `vision bench` (with `--gesture`: every model on every device, 100 runs) shows that two
models do not run on the CPU with OpenVINO 2025.4: the face mesh (`[CPU] MaxPool ... Check
'batch_size.is_dynamic() || batch_size.get_length() > 0' failed`, a batch of 0 inside the graph) and the gesture
classifier (an empty output). Compiling for the CPU without the cache, and giving the request input tensors of
the fixed shape, change nothing. All seven run on the NPU and the GPU. So a PC with neither a working NPU nor GPU
cannot run the face models: the camera then does not start and the lane says why (`... runs on none of ...`).
The figures for each model and device are in `docs/vision-measurements.md`.

## How close the lane is to MediaPipe (tools/vision-check)

The C# glue (detector decoding, crops, landmark projection, tracking rectangles, blendshape input, gesture
embedder input) is checked against MediaPipe's own Python package, both in one process, on the same frames.
Measured 18 Dec 2026, models on the NPU:

| What | Source | Result |
| --- | --- | --- |
| face found | camera, 348 frames | both on every frame |
| face landmarks | same | mean 0.88% of the eye distance apart (p95 1.67%) |
| blendshapes | same | mean 0.004 apart (the gesture ones: mean 0.003, worst 0.17 on one frame) |
| head yaw / pitch / roll | same | within 1.1 / 0.9 / 1.1 degrees of MediaPipe's transformation matrix after a fixed offset (0.7 / -0.9 / 1.7 degrees); correlation 0.994 / 0.998 / 0.955 |
| hand landmarks | MediaPipe's six public hand pictures, 30 frames each | 0.35-1.1% of the palm apart |
| gesture label | same | 100% the same (Thumb_Up, Victory, Pointing_Up, Closed_Fist, Open_Palm, None) |
| pinch ratio | same | under 0.01 apart |

The head pose is the lane's own (axes from the eye corners, forehead and chin), not MediaPipe's matrix (which
needs its canonical face mesh); the fixed offset goes away in calibration (Step 4).
