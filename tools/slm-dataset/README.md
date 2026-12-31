# Block 6b fine-tuning dataset

Training data for fine-tuning Phi-4-mini on Block 6b's job: read the menu `SlmPrompt` builds and
answer with one menu number, or 0. Each example is the exact prompt `SlmEscalation` sends (the
system text, then `APP` / `FOCUSED FIELD` / `LIST` / `MENU` / `RECENT COMMANDS` / `HEARD`) and
the right answer. A smaller part covers the second question, the app name (`SlmPrompt.AppSystem`).

Nothing outside this folder was changed. The generator reads `data/commands.yaml` and
`data/understand.yaml` for the live menu and settings, and keeps everything in `data/suite.yaml`
and `data/bench.yaml` out, so those stay a fair test.

## Versions

| Folder | What | Used by |
| --- | --- | --- |
| `out/` | v1: 24 screens | the first Colab run (and the 32.7% baseline on the laptop) |
| `out-v2/` | v2: adds the "Save changes?" prompts of Word, Notepad and Paint (183 training answers: Save, Don't Save, Cancel in other words), and drops follow-ups and one-word names on those buttons | the next run |

`python generate.py` writes `out/`: use `--out out-v2` to rebuild v2 without touching v1.
Score both before training on the same file (`eval_model.py --data out-v2/valid.jsonl`).

## What is in `out/`

| File | What |
| --- | --- |
| `train.jsonl` | 10,003 examples, `{"messages": [system, user, assistant]}`, the chat format Unsloth and TRL take |
| `valid.jsonl` | 1,201 examples: 15% of the phrasings and all of Excel are never in training |
| `*.meta.jsonl` | one line per example, same order: category, intent, app, question, field, list, heard, label |
| `stats.md` | counts by category, app, question, field kind, list state |
| `samples.md` | eight examples per category, readable, and one whole prompt |

Answer 0 in 44% of the menu picks. Scroll up 537, scroll down 506. Menus run from 10 to 133
items. The longest prompt is about 1,100 tokens: `max_seq_length` 2048 is plenty.

## Categories

**The answer is a menu item**

| # | Category | Train | Examples |
| --- | --- | --- | --- |
| 1 | scroll | 783 | "move up a little", "go little bit down", "show me what's below", "page up" |
| 2 | amount | 209 | "go down five", "scroll up 3 times" (the code reads the number) |
| 3 | window_app | 939 | "fire up spotify", "back to chrome", "shut this", "put this away", "take me back" |
| 4 | field_edit | 730 | "control c", "put it here", "take that back", "next box", "press enter" |
| 5 | lists | 313 | "make a bullet list", "next point", "move it in", "stop the bullets" |
| 6 | captions_changes | 209 | "turn on subtitles", "what did you change" |
| 7 | control | 2,087 | "hit the send button", "the paper clip", "make it bold", "mute myself", "open the font list", "put the cursor in the search box" |
| 8 | follow_up | 261 | "again", "press it again" after `invoke Send` |
| 9 | self_correction | 157 | "scroll up, no, down", "paste, i mean copy" |

**The answer is 0**

| # | Category | Train | Examples |
| --- | --- | --- | --- |
| 10 | talk | 939 | "i'll send it tomorrow", "we need to scroll through the report later", "kindly do the needful" |
| 11 | room | 313 | "close the door", "open the window it's hot", "bhaiya close the gate" |
| 12 | filler | 313 | "okay", "hello hello hello", "achha", "where was i" |
| 13 | question | 209 | "what time is it", "what can you do" |
| 14 | cant_do | 470 | "zoom in", "volume up", "print this", "scroll left", "redo" (each skips screens where it does fit, e.g. Word's Zoom In) |
| 15 | assistant | 157 | "stop listening to me", "switch to dictation" (off the menu on purpose: `slm.menu_exclude`) |
| 16 | other_app | 261 | "click send on whatsapp" while Outlook is in front |
| 17 | multi_step | 261 | "copy everything", "switch to word and make it bold" (one number cannot say a plan) |
| 18 | vague | 157 | "click it", "that one" |
| 19 | control_on_short | 522 | a control request on the commands-alone menu: 0 = ask again with the full menu |
| 20 | missing | 313 | a control from another app ("mute myself" in Notepad) |

Also 0: field commands with no text field focused ("copy that" in File Explorer, unless the
screen has a Copy button), list commands outside a list, and "a bit more" after a scroll (below).

**App name** (separate question, 400 in train): "bring up the calculator" -> `Calculator`,
"switch to cloud app" -> `Claude`, including apps outside `known_apps`.

**Variation everywhere:** 17 apps, 24 screens, 627 controls (`screens.yaml`), with and without a
text field (all six field kinds), all three list states, disabled controls, look-alike names,
names with shortcuts ("Mic (Ctrl+Shift+M)"). Both questions (commands-alone menu 41%, full menu
59%). RECENT COMMANDS empty half the time. 20% of menus shuffled within each group, so the model
reads the menu instead of learning "down = 7". Polite openers and endings ("kindly", "do one
thing", "na", "only"), fillers, a stammered first word, mild speech-recognition mistakes
("bowled" for bold, "sand" for send).

## Labelling rules

- A plain command beats a control that does the same thing: "click the back button" -> `go back`,
  the window's Close button -> `close window`. When the plain command is not on the menu (no text
  field), the control is used ("hit undo" in Word with no field -> `click Undo`).
- A control request: click, else toggle, else expand, else go to (a tree item or tab is selected
  with `go to`, as in `bench.yaml`). Toggle words prefer `toggle`. Two controls with the same name
  on one screen are never a target: either could be meant.
- When the right item is not on this menu, the answer is 0.

## Use it

```
python generate.py --selftest     # the prompt port still matches the C#
python generate.py                # rebuild out/ (about 20 s); --train / --valid / --seed
python check.py                   # every answer re-checked against the menu in its prompt
python eval_model.py              # score the running OVMS model on out/valid.jsonl
```

Needs Python 3.10+ and PyYAML (`pip install pyyaml`); `eval_model.py` needs only the standard
library.

**Rebuild whenever `commands.yaml`, `SlmPrompt.System`, the menu order or `menu_exclude`
changes.** The numbers in the data are only right for the menu they were made from.
`slm_prompt.py` is a Python port of `SlmPrompt.cs` and `ActionCatalog.cs`; `--selftest` checks it
against the menu numbers `SlmEscalationTests` and the README pin down, and runs before every
build.

**Before training,** run `eval_model.py` on today's model for a baseline. Read it by category
rather than the total: a model that always says 0 already gets 44%.

**Training:** `train_colab.ipynb` does it on a free Colab T4 (upload it with File → Upload
notebook; `make_notebook.py` writes it). It tokenizes each example itself so the loss covers the
answer and `<|end|>` only, uses QLoRA (r 16, all linear layers, 4-bit base, fp16), 6,000 examples
by default (about an hour), saves checkpoints to Drive every 50 steps and resumes from them, and
scores before and after with the same rules as `eval_model.py`. Pinned: transformers 4.57.6,
trl 0.22.2, peft 0.22.0, datasets 5.0.1, accelerate 1.16.0 (dry-run tested on a small stand-in).

LoRA on the assistant turn only (completion-only loss), `max_seq_length` 2048.
The answers are one token each, as the app already relies on (`max_tokens` 1). After training,
merge, export with `optimum-cli export openvino --weight-format int4 --sym --ratio 1.0
--group-size 128`, run `eval_model.py --model <new id>`, then `:suite` and `:bench`.

## Step 5b: merge and convert on the laptop

`merge_and_export.py` adds the trained add-on (the `adapter` folder from Drive, or its .zip) to
Phi-4-mini from the Hugging Face cache and converts the result for OVMS, with the Python and
libraries of the earlier NPU export, so nothing new is installed:

```
& "$env:USERPROFILE\ovms\python\python.exe" merge_and_export.py --adapter <adapter folder or .zip>
.\scripts\ovms-npu.ps1 -Device GPU -ModelPath "$env:USERPROFILE\ovms-models\phi4mini-menu-int4-sym-g128" -ModelName phi4mini-menu
```

The merge (W += B·A·alpha/r, one weight file at a time) matches PEFT's `merge_and_unload` exactly;
the conversion is `optimum-cli export openvino --weight-format int4 --sym --ratio 1.0 --group-size 128`.
Needs about 10 GB free on C: while it runs (the 7.6 GB merged copy is deleted at the end).

## Known limits

- **"A bit more" after a scroll.** RECENT COMMANDS records `scroll <window title>` with no
  direction (`PipelineState.Apply`), so the model cannot know which way to go: those examples
  are labelled 0. Adding the direction there (e.g. `scroll down <title>`) and rebuilding would
  let it learn them.
- **The pre-filter.** 16% of the examples that should pick an item contain no word from
  `slm.action_words` ("a bit down", "put this away", "start a bullet list"), so today they
  never reach the model. They are kept: they cost nothing and are right if the filter widens.
  Words worth adding: up, down, start, bring, pull, put, list, captions, page.
- **The screens are written by hand**, modelled on real UI Automation reads, not captured.
  Real reads from your own apps, added to `screens.yaml`, would make it closer still.
- **English with Indian-English phrasing only.** No Hindi or Hinglish beyond a few particles,
  since Parakeet v2 transcribes English.
