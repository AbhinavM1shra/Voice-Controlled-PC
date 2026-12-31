#!/usr/bin/env python3
"""
Step 5b: put the trained LoRA add-on into Phi-4-mini and convert it for OpenVINO Model Server.

    C:\\Users\\krish\\ovms\\python\\python.exe merge_and_export.py --adapter <folder from Drive>

Runs with the same Python and libraries as the earlier NPU export (OVMS's own Python 3.14 and
C:\\Users\\krish\\ovms-export\\site), so nothing new needs installing.

1. Merge. Reads Phi-4-mini from the Hugging Face cache (downloads it only if it is not there),
   adds the add-on to the weights it trained (W += B @ A * alpha / r), one weight file at a
   time, and writes the merged model to --merged (about 7.6 GB, deleted at the end unless
   --keep-merged).
2. Convert. The same conversion as scripts\\ovms-npu.ps1's model: optimum-cli export openvino
   --weight-format int4 --sym --ratio 1.0 --group-size 128 (about 2.5 GB), into --out, with the
   OpenVINO tokenizer files OVMS needs.

Then serve it:  .\\scripts\\ovms-npu.ps1 -Device GPU -ModelPath <out> -ModelName phi4mini-menu
"""
from __future__ import annotations

import argparse
import json
import os
import shutil
import sys
import time
import zipfile
from pathlib import Path

HOME = Path(os.environ.get("USERPROFILE") or Path.home())
SITE = HOME / "ovms-export" / "site"
if SITE.exists() and str(SITE) not in sys.path:
    sys.path.insert(0, str(SITE))   # OVMS's embedded Python ignores PYTHONPATH (it has a ._pth file)

BASE = "microsoft/Phi-4-mini-instruct"
NOT_COPIED = (".py", ".safetensors", ".bin", ".pt", ".gguf", ".msgpack", ".h5")


def find_adapter(path: Path) -> Path:
    """The folder with adapter_config.json: the given folder, a folder in it, or inside a zip."""
    if path.suffix.lower() == ".zip":
        target = path.with_suffix("")
        with zipfile.ZipFile(path) as z:
            z.extractall(target)
        path = target
    hits = sorted(path.rglob("adapter_config.json"))
    if not hits:
        sys.exit(f"No adapter_config.json in {path}. Download the 'adapter' folder from Drive "
                 "(slm-finetune/adapter, or the last checkpoints/checkpoint-* folder) and pass it with --adapter.")
    return hits[0].parent


def lora_deltas(adapter: Path):
    """{base weight name: delta tensor (float32)} from a PEFT LoRA adapter."""
    import torch
    from safetensors.torch import load_file

    cfg = json.loads((adapter / "adapter_config.json").read_text(encoding="utf-8"))
    if cfg.get("use_dora"):
        sys.exit("This add-on uses DoRA, which this script does not merge.")
    r, alpha = cfg["r"], cfg["lora_alpha"]
    scale = alpha / (r ** 0.5) if cfg.get("use_rslora") else alpha / r
    weights = adapter / "adapter_model.safetensors"
    if not weights.exists():
        sys.exit(f"No adapter_model.safetensors in {adapter}.")
    tensors = load_file(str(weights))
    deltas = {}
    for key, a in tensors.items():
        if ".lora_A." not in key:
            continue
        b = tensors[key.replace(".lora_A.", ".lora_B.")]
        name = key.replace(".lora_A.weight", ".weight").replace(".lora_A.default.weight", ".weight")
        if name.startswith("base_model.model."):
            name = name[len("base_model.model."):]
        deltas[name] = (b.float() @ a.float()) * scale
    if not deltas:
        sys.exit(f"No LoRA weights found in {weights}.")
    return deltas, scale, cfg


def merge(adapter: Path, merged: Path, base_dir: Path):
    import torch
    from safetensors import safe_open
    from safetensors.torch import save_file

    deltas, scale, cfg = lora_deltas(adapter)
    print(f"add-on: {len(deltas)} weights, r {cfg['r']}, alpha {cfg['lora_alpha']} (scale {scale:g}), from {adapter}")
    merged.mkdir(parents=True, exist_ok=True)
    for f in base_dir.iterdir():                       # config, tokenizer and chat template, as they came
        if f.is_file() and not f.name.endswith(NOT_COPIED):
            shutil.copy2(f, merged / f.name)
    config = json.loads((merged / "config.json").read_text(encoding="utf-8"))
    config.pop("auto_map", None)                       # use transformers' own Phi-3 code
    (merged / "config.json").write_text(json.dumps(config, indent=2), encoding="utf-8")

    left = set(deltas)
    shards = sorted(base_dir.glob("*.safetensors"))
    for shard in shards:
        out = {}
        with safe_open(str(shard), framework="pt") as f:
            for key in f.keys():
                t = f.get_tensor(key)
                if key in deltas:
                    d = deltas[key]
                    if d.shape != t.shape:
                        sys.exit(f"{key}: add-on shape {tuple(d.shape)} does not fit the model's {tuple(t.shape)}.")
                    t = (t.float() + d).to(t.dtype)
                    left.discard(key)
                out[key] = t
        save_file(out, str(merged / shard.name), metadata={"format": "pt"})
        print(f"  merged {shard.name}")
        del out
    if left:
        sys.exit(f"{len(left)} add-on weights have no match in the model, for example {sorted(left)[0]}.")
    if (base_dir / "model.safetensors.index.json").exists():
        shutil.copy2(base_dir / "model.safetensors.index.json", merged / "model.safetensors.index.json")


def export(merged: Path, out: Path):
    from optimum.commands.optimum_cli import main as optimum_cli

    argv = ["optimum-cli", "export", "openvino", "--model", str(merged), "--task", "text-generation-with-past",
            "--weight-format", "int4", "--sym", "--ratio", "1.0", "--group-size", "128", str(out)]
    print(" ".join(argv))
    sys.argv = argv
    optimum_cli()


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--adapter", type=Path, required=True, help="the 'adapter' folder (or its .zip) from Drive")
    ap.add_argument("--out", type=Path, default=HOME / "ovms-models" / "phi4mini-menu-int4-sym-g128")
    ap.add_argument("--merged", type=Path, default=HOME / "ovms-models" / "phi4mini-menu-merged")
    ap.add_argument("--keep-merged", action="store_true", help="keep the 7.6 GB merged model")
    ap.add_argument("--base-dir", type=Path, help="a local copy of microsoft/Phi-4-mini-instruct (default: the HF cache)")
    args = ap.parse_args()

    started = time.time()
    adapter = find_adapter(args.adapter)
    if args.base_dir:
        base_dir = args.base_dir
    else:
        from huggingface_hub import snapshot_download
        try:
            base_dir = Path(snapshot_download(BASE, local_files_only=True))
            print(f"Phi-4-mini from the cache: {base_dir}")
        except Exception:  # noqa: BLE001
            print("Phi-4-mini is not in the cache: downloading it (7.6 GB, about 10 minutes)")
            base_dir = Path(snapshot_download(BASE))
    if not list(base_dir.glob("*.safetensors")):
        sys.exit(f"No model weights in {base_dir}.")

    print("\n1/2 merging")
    merge(adapter, args.merged, base_dir)
    print("\n2/2 converting for OpenVINO (int4, symmetric, group 128)")
    export(args.merged, args.out)
    if not (args.out / "openvino_model.xml").exists():
        sys.exit(f"The conversion did not write {args.out / 'openvino_model.xml'}.")
    if not args.keep_merged:
        shutil.rmtree(args.merged, ignore_errors=True)
    size = sum(f.stat().st_size for f in args.out.iterdir() if f.is_file()) / 1e9
    print(f"\ndone in {(time.time() - started) / 60:.0f} min: {args.out} ({size:.1f} GB)")
    print("Serve it:  .\\scripts\\ovms-npu.ps1 -Device GPU -ModelPath "
          f"\"{args.out}\" -ModelName phi4mini-menu")


if __name__ == "__main__":
    main()
