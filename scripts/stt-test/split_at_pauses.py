"""Splits a 16 kHz mono WAV into one file per spoken line, at the pauses between them.

Usage: python split_at_pauses.py <in.wav> <out_dir> [min_pause_ms]
Energy per 20 ms frame; a pause is min_pause_ms (default 700) below a threshold set from the
recording's own quiet and loud levels. Each piece keeps 150 ms of margin either side.
"""
import os
import sys

import numpy as np
from scipy.io import wavfile

src, out_dir = sys.argv[1], sys.argv[2]
min_pause_ms = int(sys.argv[3]) if len(sys.argv) > 3 else 700
rate, audio = wavfile.read(src)
if audio.ndim > 1:
    audio = audio.mean(axis=1)
audio = audio.astype(np.float32)
if np.abs(audio).max() > 1.5:
    audio /= 32768.0
assert rate == 16000, f"expected 16 kHz, got {rate}"

frame = rate // 50  # 20 ms
n = len(audio) // frame
rms = np.sqrt((audio[: n * frame].reshape(n, frame) ** 2).mean(axis=1) + 1e-12)
db = 20 * np.log10(rms)
quiet, loud = np.percentile(db, 10), np.percentile(db, 95)
threshold = quiet + 0.35 * (loud - quiet)
voiced = db > threshold

min_pause = min_pause_ms // 20
segments, start, silent = [], None, 0
for i, v in enumerate(voiced):
    if v:
        if start is None:
            start = i
        silent = 0
    elif start is not None:
        silent += 1
        if silent >= min_pause:
            segments.append((start, i - silent + 1))
            start, silent = None, 0
if start is not None:
    segments.append((start, n))
segments = [(a, b) for a, b in segments if (b - a) * 20 >= 250]  # drop clicks

os.makedirs(out_dir, exist_ok=True)
margin = int(0.15 * rate)
for k, (a, b) in enumerate(segments, 1):
    lo, hi = max(0, a * frame - margin), min(len(audio), b * frame + margin)
    piece = (np.clip(audio[lo:hi], -1, 1) * 32767).astype(np.int16)
    wavfile.write(os.path.join(out_dir, f"{k:02d}.wav"), rate, piece)
    print(f"{k:02d} {lo / rate:7.2f}s - {hi / rate:7.2f}s ({(hi - lo) / rate:.2f}s)")
print(f"{len(segments)} pieces; threshold {threshold:.1f} dB (quiet {quiet:.1f}, loud {loud:.1f})")
