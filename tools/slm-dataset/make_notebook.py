#!/usr/bin/env python3
"""Writes train_colab.ipynb: steps 3 and 4 of the fine-tune (train in Colab, then check)."""
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent

MD_INTRO = """# Block 6b: fine-tune Phi-4-mini (steps 3 and 4)

Trains a small LoRA add-on so Phi-4-mini gets better at picking the menu number. Run the cells
**from top to bottom**: click a cell, press **Shift+Enter**, wait until it finishes (the ▶ stops
spinning), then the next one.

Before you start: **Runtime → Change runtime type → T4 GPU**, and the three files
(`train.jsonl`, `valid.jsonl`, `valid.meta.jsonl`) in a Drive folder called `slm-finetune`.

| Cell | What it does | Time |
| --- | --- | --- |
| 1 | checks the GPU | seconds |
| 2 | installs the training libraries | 2-3 min |
| 3 | connects Google Drive (a pop-up asks you to allow it) | seconds |
| 4 | reads and prepares the data | 1 min |
| 5 | downloads Phi-4-mini (7.6 GB) and loads it | 3-5 min |
| 6 | the scoring helper | seconds |
| 7 | scores the model **before** training, on 300 examples | 2 min |
| 8 | **trains** (saves progress to Drive every 50 steps) | about 1 hour |
| 9 | saves the trained add-on to Drive | seconds |
| 10 | **step 4**: scores it **after** training | 5-8 min |

**If Colab disconnects during training:** reconnect, then run every cell again from the top
(skip 7). Cell 8 picks up from the last saved step.

A yellow warning about `HF_TOKEN` is normal: Phi-4-mini is public and needs no login.

If Colab asks you to **restart the session** after cell 2, click Restart, then continue from
**cell 3** (a restart forgets cells 3-9, not the installed libraries)."""

C1 = """# Cell 1: which GPU did Colab give us? It should say Tesla T4.
!nvidia-smi --query-gpu=name,memory.total --format=csv"""

C2 = """# Cell 2: install the training libraries (2-3 minutes). The versions are pinned: tested together.
!pip install -q "transformers==4.57.6" "trl==0.22.2" "peft==0.22.0" "datasets==5.0.1" "accelerate==1.16.0" bitsandbytes
print("installed")"""

C3 = """# Cell 3: connect Google Drive and set the options.
import warnings
warnings.filterwarnings("ignore", category=FutureWarning)   # library notices about future versions: harmless
from google.colab import drive
drive.mount("/content/drive")

import os
DRIVE = "/content/drive/MyDrive/slm-finetune"   # the folder with train.jsonl, valid.jsonl, valid.meta.jsonl
TRAIN_EXAMPLES = 6000   # of 10,003. All of them works too and takes about twice as long.
EPOCHS = 1              # passes over the training examples

for f in ("train.jsonl", "valid.jsonl", "valid.meta.jsonl"):
    path = f"{DRIVE}/{f}"
    print(("found   " if os.path.exists(path) else "MISSING ") + path)
assert os.path.exists(f"{DRIVE}/train.jsonl") and os.path.exists(f"{DRIVE}/valid.jsonl"), \\
    "Upload train.jsonl and valid.jsonl to a Drive folder called slm-finetune first."
"""

C4 = """# Cell 4: read the data and turn it into tokens, exactly as the app's model server will see it.
assert "DRIVE" in globals(), "Run cell 3 first."
import json
from datasets import load_dataset, Dataset
from transformers import AutoTokenizer

BASE = "microsoft/Phi-4-mini-instruct"
tokenizer = AutoTokenizer.from_pretrained(BASE)
END = "<|end|>"

def encode(row):
    m = row["messages"]
    # the prompt: system + user, ending with <|assistant|>, as OVMS builds it from the chat template
    prompt = tokenizer.apply_chat_template(m[:2], add_generation_prompt=True)
    # the answer the model learns to write: the number (or app name), then <|end|>
    answer = tokenizer(m[2]["content"] + END, add_special_tokens=False)["input_ids"]
    return {"input_ids": prompt + answer, "completion_mask": [0] * len(prompt) + [1] * len(answer)}

train_all = load_dataset("json", data_files=f"{DRIVE}/train.jsonl", split="train")
train = train_all.shuffle(seed=7).select(range(min(TRAIN_EXAMPLES, len(train_all))))
train = train.map(encode, remove_columns=["messages"])

valid_rows = [json.loads(line) for line in open(f"{DRIVE}/valid.jsonl", encoding="utf-8")]
meta_path = f"{DRIVE}/valid.meta.jsonl"
valid_meta = [json.loads(line) for line in open(meta_path, encoding="utf-8")] if os.path.exists(meta_path) else [{} for _ in valid_rows]
eval_small = Dataset.from_list(valid_rows[:200]).map(encode, remove_columns=["messages"])

lengths = [len(x) for x in train["input_ids"]]
example = train[0]
print(f"{len(train)} training examples, {len(valid_rows)} for checking")
print(f"tokens per example: average {sum(lengths) // len(lengths)}, longest {max(lengths)}")
print("end of one example:  ", repr(tokenizer.decode(example["input_ids"][-25:])))
print("what it learns there:", repr(tokenizer.decode([t for t, k in zip(example["input_ids"], example["completion_mask"]) if k])))
"""

C5 = """# Cell 5: download Phi-4-mini (7.6 GB, a few minutes) and load it in 4-bit so it fits the T4.
assert "train" in globals(), "Run cells 3 and 4 first (Colab forgets them after a restart)."
import torch
from transformers import AutoModelForCausalLM, BitsAndBytesConfig

model = AutoModelForCausalLM.from_pretrained(
    BASE,
    quantization_config=BitsAndBytesConfig(
        load_in_4bit=True, bnb_4bit_quant_type="nf4",
        bnb_4bit_compute_dtype=torch.float16, bnb_4bit_use_double_quant=True),
    dtype=torch.float16,
    device_map={"": 0},
    attn_implementation="sdpa",
)
print(f"loaded; GPU memory in use: {torch.cuda.memory_allocated() / 1e9:.1f} GB")
"""

C6 = """# Cell 6: the scoring helper (the same rules as eval_model.py on your laptop).
assert "valid_rows" in globals(), "Run cells 3 and 4 first."
import torch, re, time
from collections import Counter, defaultdict

def menu_number(text):
    \"\"\"SlmText.MenuNumber: the number the answer starts with; 0 for a word meaning none.\"\"\"
    s = text.lstrip()
    m = re.match(r"\\d{1,4}", s)
    if m:
        return int(m.group())
    word = re.match(r"[A-Za-z]*", s).group().lower()
    return 0 if word in {"none", "nothing", "no", "zero", "null"} else None

@torch.no_grad()
def score(model, n=None, min_confidence=0.6):
    model.eval()
    rows = valid_rows[:n] if n else valid_rows
    by_cat, total = defaultdict(Counter), Counter()
    started = time.time()
    for i, row in enumerate(rows):
        msgs, cat = row["messages"], valid_meta[i].get("category", "?")
        want = msgs[2]["content"]
        ids = torch.tensor([tokenizer.apply_chat_template(msgs[:2], add_generation_prompt=True)], device=model.device)
        if not msgs[1]["content"].startswith("APP: "):          # the app-name question
            out = model.generate(input_ids=ids, max_new_tokens=8, do_sample=False, pad_token_id=tokenizer.eos_token_id)
            text = tokenizer.decode(out[0, ids.shape[1]:], skip_special_tokens=True)
            got = text.split("\\n")[0].strip().strip("\\"'`").rstrip(".!,;:").strip()
            outcome = "right" if got.lower() == want.lower() else "wrong"
        else:                                                      # one token, like the app (max_tokens 1)
            probs = torch.softmax(model(input_ids=ids).logits[0, -1].float(), dim=-1)
            p, token = probs.max(dim=-1)
            number = menu_number(tokenizer.decode([token.item()]))
            if number is None:
                outcome = "not_a_number"
            elif str(number) != want:
                outcome = "wrong"
            elif number != 0 and p.item() < min_confidence:
                outcome = "unsure"
            else:
                outcome = "right"
        by_cat[cat][outcome] += 1
        total[outcome] += 1
        if (i + 1) % 100 == 0:
            print(f"  {i + 1} done, right so far {100 * total['right'] / (i + 1):.0f}%")
    k = sum(total.values())
    print(f"\\nright {total['right']} of {k} ({100 * total['right'] / k:.1f}%); unsure {total['unsure']}; "
          f"wrong {total['wrong']}; not a number {total['not_a_number']}  ({time.time() - started:.0f} s)")
    print(f"{'category':<18}{'right':>7}{'unsure':>8}{'wrong':>7}{'n':>5}")
    for cat, c in sorted(by_cat.items()):
        m = sum(c.values())
        print(f"{cat:<18}{100 * c['right'] / m:>6.0f}%{c['unsure']:>8}{c['wrong'] + c['not_a_number']:>7}{m:>5}")
    return 100 * total["right"] / k

print("ready")
"""

C7 = """# Cell 7 (optional): the score BEFORE training, on the first 300 checking examples.
assert "model" in globals() and "score" in globals(), "Run cells 5 and 6 first."
# It should land near your laptop's 32.7%: that shows the prompts here match the app's.
before = score(model, n=300)
"""

C8 = """# Cell 8: TRAIN. About 1 hour for 6,000 examples. Keep this tab open.
# Progress is saved to Drive every 50 steps; after a disconnect, run all cells again (skip 7) and it continues.
assert "model" in globals() and "train" in globals(), "Run cells 3, 4 and 5 first."
import glob
from peft import LoraConfig
from trl import SFTConfig, SFTTrainer

CHECKPOINTS = f"{DRIVE}/checkpoints"
args = SFTConfig(
    output_dir=CHECKPOINTS,
    max_length=2048,                    # the longest example is about 1,100 tokens: nothing is cut
    completion_only_loss=True,          # learn only the answer, not the prompt
    per_device_train_batch_size=2,
    gradient_accumulation_steps=8,      # 16 examples per step
    num_train_epochs=EPOCHS,
    learning_rate=2e-4,
    lr_scheduler_type="cosine",
    warmup_ratio=0.05,
    logging_steps=10,
    eval_strategy="steps", eval_steps=100, per_device_eval_batch_size=2,
    save_strategy="steps", save_steps=50, save_total_limit=2,
    fp16=True,                          # the T4 has no bf16
    gradient_checkpointing=True, gradient_checkpointing_kwargs={"use_reentrant": False},
    optim="paged_adamw_8bit",
    report_to="none",
    seed=7,
)
trainer = SFTTrainer(
    model=model, args=args, train_dataset=train, eval_dataset=eval_small, processing_class=tokenizer,
    peft_config=LoraConfig(r=16, lora_alpha=32, lora_dropout=0.05, target_modules="all-linear", task_type="CAUSAL_LM"),
)
checkpoints = sorted(glob.glob(f"{CHECKPOINTS}/checkpoint-*"), key=lambda p: int(p.rsplit("-", 1)[1]))
if checkpoints:
    print("continuing from", checkpoints[-1])
trainer.train(resume_from_checkpoint=checkpoints[-1] if checkpoints else None)
"""

C9 = """# Cell 9: save the trained add-on (about 60 MB) to Drive. Step 5 merges it into the model.
assert "trainer" in globals(), "Run cell 8 first."
trainer.model.save_pretrained(f"{DRIVE}/adapter")
tokenizer.save_pretrained(f"{DRIVE}/adapter")
print("saved to", f"{DRIVE}/adapter")
"""

MD_STEP4 = """## Step 4: check it

Cell 10 scores the trained model on all 1,201 checking examples (the same ones your laptop scored:
**32.7%** before). Paste the result back into the chat."""

C10 = """# Cell 10: the score AFTER training, on all 1,201 checking examples (5-8 minutes).
assert "trainer" in globals() and "score" in globals(), "Run cells 6 and 8 first."
after = score(trainer.model)
print(f"\\nlaptop before training: 32.7% (all 1,201)")
if "before" in globals():
    print(f"here before training:   {before:.1f}% (first 300)")
print(f"here after training:    {after:.1f}% (all 1,201)")
"""

CELLS = [("markdown", MD_INTRO), ("code", C1), ("code", C2), ("code", C3), ("code", C4), ("code", C5),
         ("code", C6), ("code", C7), ("code", C8), ("code", C9), ("markdown", MD_STEP4), ("code", C10)]


def notebook():
    cells = []
    for kind, src in CELLS:
        lines = src.strip("\n").split("\n")
        source = [l + "\n" for l in lines[:-1]] + [lines[-1]]
        cell = {"cell_type": kind, "metadata": {}, "source": source}
        if kind == "code":
            cell.update({"execution_count": None, "outputs": []})
        cells.append(cell)
    return {"cells": cells, "metadata": {"accelerator": "GPU", "colab": {"provenance": [], "gpuType": "T4"},
                                         "kernelspec": {"display_name": "Python 3", "name": "python3"},
                                         "language_info": {"name": "python"}},
            "nbformat": 4, "nbformat_minor": 0}


if __name__ == "__main__":
    out = HERE / "train_colab.ipynb"
    out.write_text(json.dumps(notebook(), indent=1, ensure_ascii=False), encoding="utf-8")
    print("wrote", out)
