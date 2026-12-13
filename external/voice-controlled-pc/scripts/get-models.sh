#!/usr/bin/env bash
# Downloads the models into ../models and checks every file against pinned SHA-256 hashes.
#   Layer 2: Silero VAD 6.3 (MIT), from the official silero-vad 6.3 release on PyPI.
#   Layer 3: Parakeet TDT 0.6B v2 int8 (CC-BY-4.0, final transcripts, ~480 MB download) and the NeMo
#            FastConformer streaming 80 ms model (NGC Terms of Use, live captions, ~450 MB), both as
#            published by sherpa-onnx on its GitHub releases.
#
#   scripts/get-models.sh            # everything
#   scripts/get-models.sh --no-live  # skip live captions
#   scripts/get-models.sh --vad-only # Layers 1-2 only
set -euo pipefail

no_live=0
vad_only=0
for arg in "$@"; do
  case "$arg" in
    --no-live) no_live=1 ;;
    --vad-only) vad_only=1 ;;
    *) echo "Unknown option $arg" >&2; exit 2 ;;
  esac
done

root="$(cd "$(dirname "$0")/.." && pwd)"
models="$root/models"
mkdir -p "$models"

sha256() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

matches() { [ -f "$1" ] && [ "$(sha256 "$1")" = "$2" ]; }

get_silero() {
  local wheel_url="https://files.pythonhosted.org/packages/45/e4/5b8e7edbd7dd64c56a5f2b6794cef3479a9cf6953cd369386a94e5a45f21/silero_vad-6.3-py3-none-any.whl"
  local wheel_sha="4ac390372ab796e13051684f3f61bb87e2ee49ed947626285f4d55a19e6a3b90"
  local model_sha="f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31"
  local target="$models/silero_vad.onnx"
  if matches "$target" "$model_sha"; then
    echo "Silero VAD already present: $target"
    return
  fi
  local tmp
  tmp="$(mktemp -d)"
  echo "Downloading silero-vad 6.3 from PyPI..."
  curl -fsSL -o "$tmp/silero_vad.whl" "$wheel_url"
  matches "$tmp/silero_vad.whl" "$wheel_sha" || { echo "Downloaded package does not match its pinned SHA-256." >&2; rm -rf "$tmp"; exit 1; }
  if command -v unzip >/dev/null 2>&1; then
    unzip -p "$tmp/silero_vad.whl" silero_vad/data/silero_vad.onnx > "$tmp/silero_vad.onnx"
  else
    python3 -I -c 'import sys, zipfile; sys.stdout.buffer.write(zipfile.ZipFile(sys.argv[1]).read("silero_vad/data/silero_vad.onnx"))' "$tmp/silero_vad.whl" > "$tmp/silero_vad.onnx"
  fi
  matches "$tmp/silero_vad.onnx" "$model_sha" || { echo "Extracted model does not match its pinned SHA-256." >&2; rm -rf "$tmp"; exit 1; }
  mv "$tmp/silero_vad.onnx" "$target"
  rm -rf "$tmp"
  echo "Saved $target"
}

# get_sherpa_model <title> <url> <folder> <file> <sha256> [<file> <sha256> ...]
get_sherpa_model() {
  local title="$1" url="$2" folder="$3"
  shift 3
  local dir="$models/$folder" present=1 args=("$@")
  for ((i = 0; i < ${#args[@]}; i += 2)); do
    matches "$dir/${args[i]}" "${args[i+1]}" || { present=0; break; }
  done
  if [ "$present" = 1 ]; then
    echo "$title already present: $dir"
    return
  fi
  local tmp
  tmp="$(mktemp -d)"
  echo "Downloading $title (this is a large file)..."
  curl -fSL -o "$tmp/$folder.tar.bz2" "$url"
  echo "Extracting $title..."
  tar -xjf "$tmp/$folder.tar.bz2" -C "$tmp"
  for ((i = 0; i < ${#args[@]}; i += 2)); do
    matches "$tmp/$folder/${args[i]}" "${args[i+1]}" || { echo "$title: ${args[i]} does not match its pinned SHA-256 (see models/README.md)." >&2; rm -rf "$tmp"; exit 1; }
  done
  rm -rf "$dir"
  mv "$tmp/$folder" "$dir"
  rm -rf "$tmp"
  echo "Saved $dir"
}

get_silero
[ "$vad_only" = 1 ] && exit 0

get_sherpa_model "Parakeet TDT 0.6B v2 int8 (final transcripts)" \
  "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2" \
  "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8" \
  encoder.int8.onnx 92a10bd9c23936ea0566c29f963bc57c2a5df4261b6a8921c39abea66557ca8b \
  decoder.int8.onnx 4d097bae3bac5c96018d5293ba39f1b657296102b142affda40378f38b020f41 \
  joiner.int8.onnx 77a29f3e5ac7d37074e0af465391b80f314015d5b97f0f90c6c7767f1d56f428 \
  tokens.txt ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d

if [ "$no_live" = 0 ]; then
  get_sherpa_model "FastConformer streaming 80 ms (live captions)" \
    "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms.tar.bz2" \
    "sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms" \
    encoder.onnx 672783b1e666cda4ba17c884ef08069e70e33cd2ff3f406cb2f143c8fe92068b \
    decoder.onnx 5aab6e8567aa2450df70c7e3e63f017b3130541397beb05aa7c284b007226490 \
    joiner.onnx a25199ddaced87069fa8017ec58056e46fbdf8b9869b847116b3ba2273c6f5b4 \
    tokens.txt 618dc110fc2213886b52e063ff42329bbdf37a266ca7705184090fa5f39f3131
fi
echo "All models present."
