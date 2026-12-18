"""Vision lane, Step 3 (development only): the lane's C# MediaPipe glue against MediaPipe itself, frame by frame.

Both run inside this one Python process: MediaPipe from its Python package, the lane's trackers (Assistant.Vision,
OpenVINO) through pythonnet. Frames stay in this process's memory and are never written anywhere; the report is
numbers only.

Sources (one of):
  --video PATH     a local video (default: understand.yaml gesture.models.check_video; never commit the video)
  --image PATH     a still image, given --frames times (for hands: MediaPipe's own hand test pictures)
  --camera N       the camera, live, for --seconds (prints the camera notice; nothing is saved)

Setup (once):
  python -m venv tools\\vision-check\\.venv
  tools\\vision-check\\.venv\\Scripts\\python -m pip install -r tools\\vision-check\\requirements.txt
  powershell -ExecutionPolicy Bypass -File scripts\\get-vision-models.ps1
  dotnet build src\\Assistant.Voice
Run:
  tools\\vision-check\\.venv\\Scripts\\python tools\\vision-check\\check.py --camera 0 --seconds 10 [--hands] [--device NPU]
"""
import argparse
import json
import math
import os
import re
import sys
import time
from pathlib import Path

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[2]
BIN = ROOT / "src" / "Assistant.Voice" / "bin" / "Debug" / "net10.0-windows10.0.22621.0"
MODELS = ROOT / "models" / "vision"
GESTURE_SHAPES = ["browInnerUp", "browOuterUpLeft", "browOuterUpRight", "mouthLeft", "mouthRight", "jawOpen", "mouthSmileLeft", "mouthSmileRight"]


def load_lane(device, hands):
    """The lane's VisionCheck from the voice app's build, in this process."""
    native = BIN / "runtimes" / "win-x64" / "native"
    if not (BIN / "Assistant.Vision.dll").exists():
        sys.exit(f"Build the voice app first (dotnet build src\\Assistant.Voice): {BIN} has no Assistant.Vision.dll")
    os.environ["PATH"] = str(native) + os.pathsep + os.environ.get("PATH", "")
    os.add_dll_directory(str(native))
    from pythonnet import load
    load("coreclr", runtime_config=str(BIN / "Assistant.Voice.runtimeconfig.json"),
         dotnet_root=os.environ.get("DOTNET_ROOT") or str(Path.home() / ".dotnet"))
    import clr  # noqa: F401  (pythonnet)
    sys.path.append(str(BIN))
    clr.AddReference("Assistant.Vision")
    from Assistant.Vision import VisionCheck
    return VisionCheck(str(MODELS), device, str(MODELS / "cache"), hands)


def load_mediapipe(hands):
    import mediapipe as mp
    from mediapipe.tasks.python import BaseOptions, vision
    face = vision.FaceLandmarker.create_from_options(vision.FaceLandmarkerOptions(
        base_options=BaseOptions(model_asset_path=str(MODELS / "face_landmarker.task")),
        running_mode=vision.RunningMode.VIDEO, num_faces=1,
        output_face_blendshapes=True, output_facial_transformation_matrixes=True))
    gestures = None
    if hands:
        gestures = vision.GestureRecognizer.create_from_options(vision.GestureRecognizerOptions(
            base_options=BaseOptions(model_asset_path=str(MODELS / "gesture_recognizer.task")),
            running_mode=vision.RunningMode.VIDEO, num_hands=1))
    return mp, face, gestures


def check_video_from_config():
    text = (ROOT / "data" / "understand.yaml").read_text(encoding="utf-8")
    m = re.search(r'^\s*check_video:\s*"?([^"#\n]*)"?', text, re.M)
    return m.group(1).strip() if m else ""


def angles_from_matrix(m):
    """Yaw, pitch, roll (degrees) from MediaPipe's facial transformation matrix, on the lane's conventions
    (yaw to the image's right, pitch up, roll with the image's y pointing down)."""
    r = np.asarray(m)[:3, :3]
    r = r / np.linalg.norm(r, axis=0)
    f = r[:, 2]
    x = r[:, 0]
    yaw = math.degrees(math.atan2(f[0], f[2]))
    pitch = math.degrees(math.atan2(f[1], math.hypot(f[0], f[2])))
    roll = math.degrees(math.atan2(-x[1], x[0]))
    return yaw, pitch, roll


def pinch(world):
    w = np.asarray(world).reshape(-1, 3)
    size = np.linalg.norm(w[0] - w[9])
    return float(np.linalg.norm(w[4] - w[8]) / size) if size > 1e-6 else 1.0


def frames(args):
    """(BGR frame, timestamp ms) pairs from the chosen source, in memory only."""
    if args.image:
        image = cv2.imread(args.image)
        if image is None:
            sys.exit(f"Could not read {args.image}")
        for i in range(args.frames):
            yield image, i * 33
        return
    if args.camera is not None:
        print("Camera on. No images are saved.")
        cap = cv2.VideoCapture(args.camera, cv2.CAP_MSMF)
        cap.set(cv2.CAP_PROP_FRAME_WIDTH, 640)
        cap.set(cv2.CAP_PROP_FRAME_HEIGHT, 480)
        start = time.perf_counter()
        last = -1
        try:
            while time.perf_counter() - start < args.seconds:
                ok, frame = cap.read()
                if not ok:
                    break
                t = int((time.perf_counter() - start) * 1000)
                if t <= last:
                    t = last + 1
                last = t
                yield frame, t
        finally:
            cap.release()
        return
    path = args.video or check_video_from_config()
    if not path:
        sys.exit("No source: give --video, --image or --camera, or set gesture.models.check_video in data/understand.yaml.")
    cap = cv2.VideoCapture(path)
    fps = cap.get(cv2.CAP_PROP_FPS) or 30
    i = 0
    try:
        while i < args.frames:
            ok, frame = cap.read()
            if not ok:
                break
            yield frame, int(i * 1000 / fps)
            i += 1
    finally:
        cap.release()


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--video")
    p.add_argument("--image")
    p.add_argument("--camera", type=int)
    p.add_argument("--seconds", type=float, default=10)
    p.add_argument("--frames", type=int, default=300)
    p.add_argument("--hands", action="store_true", help="also hands and gestures (--gesture=all)")
    p.add_argument("--device", default="NPU,GPU,CPU", help="the lane's devices, in order")
    p.add_argument("--json", help="also write the report (numbers only) to this file")
    args = p.parse_args()

    lane = load_lane(args.device, args.hands)
    mp, mp_face, mp_gestures = load_mediapipe(args.hands)
    print(f"Lane models: {lane.Devices}")

    n = 0
    face_both = face_only_mp = face_only_lane = 0
    nme, blend_mae, blend_gesture_mae, blend_gesture_max = [], [], [], 0.0
    pose_lane, pose_mp = [], []
    hand_both = hand_only_mp = hand_only_lane = 0
    hand_nme, gesture_same, pinch_diff = [], 0, []
    gesture_pairs = {}

    for frame, t in frames(args):
        n += 1
        h, w = frame.shape[:2]
        bgra = np.ascontiguousarray(cv2.cvtColor(frame, cv2.COLOR_BGR2BGRA))
        ours = json.loads(lane.Process(bgra.ctypes.data, w, h, w * 4, t))
        image = mp.Image(image_format=mp.ImageFormat.SRGB, data=np.ascontiguousarray(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)))
        theirs = mp_face.detect_for_video(image, t)

        has_mp = bool(theirs.face_landmarks)
        has_lane = "face" in ours
        if has_mp and has_lane:
            face_both += 1
            ref = np.array([[l.x * w, l.y * h] for l in theirs.face_landmarks[0]])
            got = np.array(ours["face"]["landmarks"]).reshape(-1, 3)[:, :2]
            eyes = np.linalg.norm(ref[33] - ref[263])
            nme.append(float(np.mean(np.linalg.norm(ref - got, axis=1)) / eyes))
            ref_b = {c.category_name: c.score for c in theirs.face_blendshapes[0]}
            got_b = ours["face"]["blendshapes"]
            names = [c.category_name for c in theirs.face_blendshapes[0]]
            diffs = [abs(ref_b[nm] - got_b[i]) for i, nm in enumerate(names) if nm != "_neutral"]
            blend_mae.append(float(np.mean(diffs)))
            g = [abs(ref_b[nm] - got_b[names.index(nm)]) for nm in GESTURE_SHAPES]
            blend_gesture_mae.append(float(np.mean(g)))
            blend_gesture_max = max(blend_gesture_max, max(g))
            pose_mp.append(angles_from_matrix(theirs.facial_transformation_matrixes[0]))
            pose_lane.append((ours["face"]["yaw"], ours["face"]["pitch"], ours["face"]["roll"]))
        elif has_mp:
            face_only_mp += 1
        elif has_lane:
            face_only_lane += 1

        if mp_gestures is not None:
            r = mp_gestures.recognize_for_video(image, t)
            has_mp = bool(r.hand_landmarks)
            has_lane = "hand" in ours
            if has_mp and has_lane:
                hand_both += 1
                ref = np.array([[l.x * w, l.y * h] for l in r.hand_landmarks[0]])
                got = np.array(ours["hand"]["landmarks"]).reshape(-1, 3)[:, :2]
                palm = np.linalg.norm(ref[0] - ref[9])
                hand_nme.append(float(np.mean(np.linalg.norm(ref - got, axis=1)) / palm))
                theirs_g = r.gestures[0][0].category_name if r.gestures and r.gestures[0] else "None"
                ours_g = ours["hand"]["gesture"]
                gesture_same += theirs_g == ours_g
                gesture_pairs[f"{theirs_g}->{ours_g}"] = gesture_pairs.get(f"{theirs_g}->{ours_g}", 0) + 1
                pinch_diff.append(abs(pinch([[l.x, l.y, l.z] for l in r.hand_world_landmarks[0]]) - ours["hand"]["pinch"]))
            elif has_mp:
                hand_only_mp += 1
            elif has_lane:
                hand_only_lane += 1

    report = {"frames": n, "lane_devices": str(lane.Devices), "lane_ms_per_model": str(lane.TakeTimes()),
              "face": {"both": face_both, "only_mediapipe": face_only_mp, "only_lane": face_only_lane}}
    if nme:
        lane_p, mp_p = np.array(pose_lane), np.array(pose_mp)
        pose = {}
        for i, name in enumerate(["yaw", "pitch", "roll"]):
            a, b = lane_p[:, i], mp_p[:, i]
            offset = float(np.mean(a - b))
            corr = float(np.corrcoef(a, b)[0, 1]) if len(a) > 2 and np.std(a) > 1e-6 and np.std(b) > 1e-6 else None
            pose[name] = {"offset_deg": round(offset, 2), "mean_abs_diff_after_offset_deg": round(float(np.mean(np.abs(a - b - offset))), 2),
                          "correlation": None if corr is None else round(corr, 3), "range_deg": round(float(np.ptp(b)), 1)}
        report["face"].update({
            "landmark_nme_percent_of_eye_distance": {"mean": round(100 * float(np.mean(nme)), 2), "p95": round(100 * float(np.percentile(nme, 95)), 2)},
            "blendshape_mean_abs_diff": round(float(np.mean(blend_mae)), 4),
            "gesture_blendshapes_mean_abs_diff": round(float(np.mean(blend_gesture_mae)), 4),
            "gesture_blendshapes_max_abs_diff": round(blend_gesture_max, 4),
            "head_pose": pose})
    if mp_gestures is not None:
        report["hand"] = {"both": hand_both, "only_mediapipe": hand_only_mp, "only_lane": hand_only_lane}
        if hand_nme:
            report["hand"].update({
                "landmark_nme_percent_of_palm": {"mean": round(100 * float(np.mean(hand_nme)), 2), "p95": round(100 * float(np.percentile(hand_nme, 95)), 2)},
                "gesture_agreement_percent": round(100 * gesture_same / hand_both, 1),
                "gesture_pairs": gesture_pairs,
                "pinch_mean_abs_diff": round(float(np.mean(pinch_diff)), 4)})
    text = json.dumps(report, indent=2)
    print(text)
    if args.json:
        Path(args.json).write_text(text, encoding="utf-8")
    lane.Dispose()


if __name__ == "__main__":
    main()
