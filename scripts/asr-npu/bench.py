"""Parakeet TDT 0.6B v2 int8: sherpa-onnx CPU (today) vs own pipeline with the encoder on OpenVINO (CPU/GPU/NPU).

usage: python -I bench.py <model_dir> <set.tsv> <mode...>
modes: sherpa_greedy sherpa_beam ort_cpu ov_CPU ov_NPU ov_GPU
"""
import sys, time, os, json
import numpy as np, soundfile as sf, jiwer, re
import kaldi_native_fbank as knf
import onnxruntime as ort

MD, SET = sys.argv[1], sys.argv[2]
MODES = sys.argv[3:]
BLANK = 1024
DURS = [0, 1, 2, 3, 4]
BUCKETS = [int(x) for x in os.environ.get("BUCKETS", "400,800,1700").split(",")]
CACHE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ovcache")

tokens = {}
for line in open(f"{MD}/tokens.txt", encoding="utf8"):
    t, i = line.rstrip("\n").rsplit(" ", 1)
    tokens[int(i)] = t

items = []
for line in open(SET, encoding="utf-8-sig"):
    p, ref = line.rstrip("\n").split("\t")
    a, sr = sf.read(p, dtype="float32", always_2d=True)
    assert sr == 16000, (p, sr)
    items.append((os.path.basename(os.path.dirname(os.path.dirname(p)))[-12:] + "/" + os.path.basename(p), a[:, 0].copy(), ref))


def norm(s):
    s = s.lower().replace("'", "")
    s = re.sub(r"[^a-z0-9 ]", " ", s)
    return " ".join(s.split())


def feats(audio):
    o = knf.FbankOptions()
    o.frame_opts.dither = 0
    o.frame_opts.remove_dc_offset = False
    o.frame_opts.window_type = "hann"
    o.frame_opts.snip_edges = False
    o.frame_opts.preemph_coeff = 0.97
    o.mel_opts.num_bins = 128
    o.mel_opts.low_freq = 0
    o.mel_opts.is_librosa = True
    o.mel_opts.high_freq = 8000
    o.use_log_fbank = True
    o.eps = 2.0 ** -24
    f = knf.OnlineFbank(o)
    f.accept_waveform(16000, audio.tolist())
    f.input_finished()
    x = np.array([f.get_frame(i) for i in range(f.num_frames_ready)], dtype=np.float32)  # [N,128]
    m = x.mean(0, keepdims=True)
    s = x.std(0, ddof=1, keepdims=True) + 1e-5
    return ((x - m) / s).T[None]  # [1,128,N]


so = ort.SessionOptions(); so.intra_op_num_threads = 4
dec = ort.InferenceSession(f"{MD}/decoder.int8.onnx", so, providers=["CPUExecutionProvider"])
joi = ort.InferenceSession(f"{MD}/joiner.int8.onnx", so, providers=["CPUExecutionProvider"])
dec_in = [i.name for i in dec.get_inputs()]


def run_dec(tok, st):
    o = dec.run(None, {dec_in[0]: np.array([[tok]], np.int32), dec_in[1]: np.array([1], np.int32), dec_in[2]: st[0], dec_in[3]: st[1]})
    return o[0], (o[2], o[3])


def greedy(enc, n):  # enc [1,1024,T]
    st = (np.zeros((2, 1, 640), np.float32), np.zeros((2, 1, 640), np.float32))
    d, st2 = run_dec(BLANK, st)
    out, t, per = [], 0, 0
    while t < n:
        lg = joi.run(None, {"encoder_outputs": enc[:, :, t:t + 1], "decoder_outputs": d})[0].reshape(-1)
        y = int(lg[:BLANK + 1].argmax()); skip = DURS[int(lg[BLANK + 1:].argmax())]
        if y != BLANK:
            out.append(y); st = st2; d, st2 = run_dec(y, st); per += 1
        if skip > 0: per = 0
        if per >= 5: per = 0; skip = 1
        if y == BLANK and skip == 0: skip = 1
        t += skip
    return "".join(tokens[i] for i in out).replace("▁", " ").strip()


class OrtEnc:
    name = "ort_cpu"
    def __init__(self):
        self.s = ort.InferenceSession(f"{MD}/encoder.int8.onnx", so, providers=["CPUExecutionProvider"])
    def __call__(self, x):
        o = self.s.run(None, {"audio_signal": x, "length": np.array([x.shape[2]], np.int64)})
        return o[0], int(o[1][0])


class OvEnc:
    def __init__(self, dev):
        import openvino as ov
        self.name = "ov_" + dev
        core = ov.Core(); core.set_property({"CACHE_DIR": CACHE})
        self.reqs = {}
        t0 = time.time()
        for T in BUCKETS:
            m = core.read_model(f"{MD}/encoder.int8.onnx")
            m.reshape({"audio_signal": [1, 128, T], "length": [1]})
            self.reqs[T] = core.compile_model(m, dev, {"PERFORMANCE_HINT": "LATENCY"}).create_infer_request()
        print(f"  [{self.name}] compile/load {len(BUCKETS)} buckets {time.time() - t0:.1f}s", flush=True)
    def __call__(self, x):
        n = x.shape[2]
        T = next((b for b in BUCKETS if b >= n), None)
        if T is None:
            raise RuntimeError(f"{n} frames > largest bucket")
        xp = np.zeros((1, 128, T), np.float32); xp[:, :, :n] = x
        r = self.reqs[T].infer({"audio_signal": xp, "length": np.array([n], np.int64)})
        v = list(r.values())
        return v[0], int(v[1][0])


results = {}
for mode in MODES:
    print(f"== {mode}", flush=True)
    rows = []
    if mode.startswith("sherpa"):
        import sherpa_onnx
        rec = sherpa_onnx.OfflineRecognizer.from_transducer(
            encoder=f"{MD}/encoder.int8.onnx", decoder=f"{MD}/decoder.int8.onnx", joiner=f"{MD}/joiner.int8.onnx",
            tokens=f"{MD}/tokens.txt", num_threads=4, model_type="nemo_transducer",
            decoding_method="greedy_search" if mode == "sherpa_greedy" else "modified_beam_search", max_active_paths=4)
        def run(a):
            s = rec.create_stream(); s.accept_waveform(16000, a); rec.decode_stream(s); return s.result.text.strip(), {}
    else:
        enc = OrtEnc() if mode == "ort_cpu" else OvEnc(mode[3:])
        def run(a):
            t0 = time.perf_counter(); x = feats(a); t1 = time.perf_counter()
            e, n = enc(x); t2 = time.perf_counter()
            txt = greedy(e, n); t3 = time.perf_counter()
            return txt, {"feat": (t1 - t0) * 1e3, "enc": (t2 - t1) * 1e3, "dec": (t3 - t2) * 1e3}
    run(items[0][1])  # warm-up
    for name, a, ref in items:
        ts = []
        for _ in range(3):
            t0 = time.perf_counter(); txt, parts = run(a); ts.append((time.perf_counter() - t0) * 1e3)
        rows.append({"wav": name, "sec": len(a) / 16000, "ms": float(np.median(ts)), "parts": parts, "text": txt, "ref": ref})
        p = " ".join(f"{k}={v:.0f}" for k, v in parts.items())
        print(f"  {name:28s} {len(a)/16000:5.1f}s {np.median(ts):7.0f} ms  {p:28s} | {txt}", flush=True)
    results[mode] = rows

json.dump(results, open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "results.json"), "w"), indent=1)
print()
for mode, rows in results.items():
    refs = [norm(r["ref"]) for r in rows]; hyps = [norm(r["text"]) for r in rows]
    short = [r["ms"] for r in rows if r["sec"] < 6]
    print(f"{mode:14s} WER {jiwer.wer(refs, hyps)*100:5.1f}%   median ms (<6 s clips) {np.median(short):6.0f}   total ms {sum(r['ms'] for r in rows):7.0f}")
if "sherpa_greedy" in results:
    base = results["sherpa_greedy"]
    for mode, rows in results.items():
        same = sum(norm(a["text"]) == norm(b["text"]) for a, b in zip(base, rows))
        print(f"{mode:14s} transcripts identical to sherpa_greedy: {same}/{len(rows)}")
