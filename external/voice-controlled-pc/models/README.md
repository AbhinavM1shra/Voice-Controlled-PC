# Models

Run `scripts/get-models.ps1` (Windows) or `scripts/get-models.sh` to download everything here and
check every file against the SHA-256 below. `-NoLive` / `--no-live` skips the live-caption model;
`-VadOnly` / `--vad-only` fetches only what Layers 1–2 need.

| Layer | Folder or file | What it does | Source | Licence |
|---|---|---|---|---|
| 2 | `silero_vad.onnx` | Voice activity detection | silero-vad 6.3 on PyPI (`silero_vad/data/silero_vad.onnx`) | MIT |
| 3 | `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/` | Final transcripts: cased, punctuated, word timings and confidences, hotwords | NVIDIA [parakeet-tdt-0.6b-v2](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2), int8 export by sherpa-onnx ([release](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models)) | CC-BY-4.0 |
| 3 | `sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms/` | Live captions while speaking (lower case, no punctuation) | NVIDIA [stt_en_fastconformer_hybrid_large_streaming_80ms](https://catalog.ngc.nvidia.com/orgs/nvidia/teams/nemo/models/stt_en_fastconformer_hybrid_large_streaming_80ms), export by sherpa-onnx (same release) | NGC Terms of Use |

## Pinned files

| File | Bytes | SHA-256 |
|---|---:|---|
| `silero_vad.onnx` | 2 204 103 | `f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31` |
| `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/encoder.int8.onnx` | 652 282 309 | `92a10bd9c23936ea0566c29f963bc57c2a5df4261b6a8921c39abea66557ca8b` |
| `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/decoder.int8.onnx` | 7 257 753 | `4d097bae3bac5c96018d5293ba39f1b657296102b142affda40378f38b020f41` |
| `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/joiner.int8.onnx` | 1 739 080 | `77a29f3e5ac7d37074e0af465391b80f314015d5b97f0f90c6c7767f1d56f428` |
| `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/tokens.txt` | 9 384 | `ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d` |
| `sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms/encoder.onnx` | 456 772 174 | `672783b1e666cda4ba17c884ef08069e70e33cd2ff3f406cb2f143c8fe92068b` |
| `sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms/decoder.onnx` | 15 753 086 | `5aab6e8567aa2450df70c7e3e63f017b3130541397beb05aa7c284b007226490` |
| `sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms/joiner.onnx` | 5 584 034 | `a25199ddaced87069fa8017ec58056e46fbdf8b9869b847116b3ba2273c6f5b4` |
| `sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms/tokens.txt` | 11 896 | `618dc110fc2213886b52e063ff42329bbdf37a266ca7705184090fa5f39f3131` |

The files are pinned, not the archives: sherpa-onnx sometimes re-packs a release archive (the
Parakeet package was re-published on 7 Nov 2026) without changing the model files. If a download
fails its check, the upstream model itself changed; compare it before updating a hash here and in
`ModelCatalog.cs`.

At start-up `vpc-listen` checks every file's size (a truncated download would otherwise crash the
process inside sherpa-onnx); `--verify-models` also checks the hashes. `SileroVad` refuses a file
with a different hash. The first run writes `bpe.vocab` next to Parakeet's `tokens.txt` (needed for
hotwords; rebuilt from `tokens.txt` if missing).

## Licences and attribution

* **Parakeet TDT 0.6B v2** — © NVIDIA, [CC-BY-4.0](https://creativecommons.org/licenses/by/4.0/):
  commercial use allowed, attribution required. Any build that ships it must credit NVIDIA and link
  the licence (e.g. in an About box).
* **FastConformer streaming 80 ms** — the NGC model card places it under the NGC Terms of Use, not
  CC-BY-4.0. Fine for evaluating the PoC; review those terms before anything ships, or replace it
  (NVIDIA's CC-BY-4.0 `stt_en_fastconformer_hybrid_large_streaming_multi` covers the same 80 ms
  setting but has no sherpa-onnx export yet). Live captions are optional: `--live none`.
* **Silero VAD** — MIT.

Models are not committed (see `.gitignore`).
