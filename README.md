# VC-PC: control a Windows PC by voice

You speak; it runs commands ("open calculator", "click Send", "select all and make it bold") or
types what you said, with punctuation, lists and numbers formatted. Everything runs on this PC.
Microphone audio is never written to disk.

## Run it

Needs Windows 11, the .NET 10 SDK, a microphone and about 1 GB free for the speech models.

Download the speech models once (checked by SHA-256, into `models/`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoLive
```

Start:

```powershell
dotnet run --project src/Assistant.Voice
```

Hold **Right Shift** while you speak, or add `-- --hands-free`. The Voice Island at the top of the
screen shows what was heard, what it did, and questions with Yes and No buttons. Its X button quits.

| Option (after `--`) | Effect |
| --- | --- |
| `--hands-free` | Listen without holding the talk key. A double tap of the key toggles this too. |
| `--talk-key <key>` | Another talk key, for example `F9`. |
| `--no-act` | Show what it would do, do nothing. |
| `--no-bar` | No Voice Island. |
| `--slm` | Check the language model, ask it a test question, then exit. |
| `--no-slm-start` | Do not start the model server when it is not running. |
| `--yes-confidence <0-1>` | A spoken yes said holding the talk key counts only at this confidence or more (default 0.5). |
| `--hands-free-yes-confidence <0-1>` | The same for a yes heard hands-free (default 0.65). |
| `--models <dir>` | Another models folder. |
| `--wav <file>` | Replay a 16 kHz WAV file instead of the microphone, then exit. |
| `--live-captions` | Live captions. Needs the FastConformer model (`get-models.ps1` without `-NoLive`); its licence terms are not settled, so it is off. |
| `--apps [name]` | List the installed apps it knows, or what one name opens, then exit. |
| `--log <file>` or `--log none` | The utterance log. Default `logs/voice-log.jsonl`: ids, confidences and timings, no words. |
| `--log-words` | Also log the words heard. Development only. |
| `--json`, `--pretty` | Also print the contract messages. |
| `--no-ocr` | Never add OCR text to the controls commands can click (see "OCR (screen text)"). |
| `--no-vision` | Do not send the model a picture of the screen (see "Seeing the screen"). |
| `--ocr-measure` | Also read the window in front with OCR at the start of each utterance, and log how long it took and how much text it found (counts only, no words). For measuring. |

While it runs you can type in its window: `slm [on|off]`, `apps [name]`, `act on|off`, `screen`,
`ocr [x2]`, `json on|off`, `hands-free on|off`, `history [clear]`, `vocabulary`, `help`, `quit`.

### Dictation

- **Command mode from the start.** The app starts in command mode, in a text box too, and switches
  only when you say "dictation mode" or "command mode" ("default mode" goes back to command mode).
  The mode you said stays when you move to another app or field. "literal ..." still types its words
  in command mode. `routing.mode_follows_focus: true` in `understand.yaml` brings back the old way
  (a focused text box means dictation mode).
- Text over 40 characters is pasted through the clipboard, which is put back afterwards; shorter text is
  typed. If another window came in front while you spoke, the one you spoke at is brought back first.
- **Type that again**, or Ctrl+Alt+V, types the last dictation again. `history` lists the last 20 (in memory only).
- Other apps' sound goes down while you speak.
- Cancelling a recording longer than 15 seconds needs a second press.
- A word you correct the same way twice after dictating is learnt. `vocabulary` lists your own words;
  `vocabulary add Raunak = rownak`, `remove`, `import` and `export` (`.hexwords` files) change them.
- **Stop dictation**, after a pause or on its own, ends hands-free listening.
- Terminals get no added full stop or capital. Modes per app and website are in `formatting.yaml` (`modes`).

Each has a switch under `dictation:` in `understand.yaml`. The ideas come from
[Hex](https://github.com/anomalyco/hex) (MIT licence).

### Numbers on screen

Say **show numbers** and every control it can act on in the window in front gets a number; say the
number ("5", or "click 5") to click it. The numbers go away after a click, when another app comes to
the front, or with **hide numbers**. While they are shown, the numbers stay on the same controls even
as the window is read again. They are drawn in a click-through window that never takes the focus and
is left out of screenshots. The bar says what to say next while numbers or the grid are up, and
"what can I say" lists both under "Numbers and keys".

### Mouse grid

"show grid" lays a 3 x 3 grid, numbered 1-9, over the window in front, for things nothing can name
(a spot in a picture, a canvas, an icon with no label). Say a number to zoom into that cell (a new
3 x 3 inside it), and "click <number>" to click the middle of a cell; a cell too small to split is
clicked when you say its number. "hide grid" takes it down. The click is refused if another window
has come over the spot.

### OCR (screen text)

`ocr` typed in the console reads the text of the app window behind it with Windows OCR and prints
the lines found with timings (`ocr x2` enlarges the image first, for small text).

Commands use OCR in two cases. When UI Automation finds fewer than 8 named controls in the window,
or 3 or more clickable controls with no name, the window is read with OCR while you are still
speaking. And when "click <name>" matches nothing, the window is read once and the command is tried
again before the language model is asked. OCR text then becomes targets like any control: unnamed
buttons get the text inside them as their name, text already in a named control is skipped, and
the rest can be clicked by name or number ("show numbers" numbers it after UI Automation's). Text
with no UI Automation element is clicked at its centre, and only if the window has not moved and no
other window covers the spot. `--no-ocr` turns this off.

How often OCR runs and how much its text counts are set in `data/understand.yaml` under
`perception:` (Week 4): `sparse_below` and `unnamed_at_least` are the two triggers above,
`always_for` lists apps always read, and `second_chance` turns the retry on or off. A near match on
OCR text counts for `ocr_factor` (0.85) of the same match on a UI Automation name, since OCR can
misread; an exact match counts in full. A read slower than `timeout_ms` (800) is dropped and the
command goes on without it, and the same window with the same controls reuses its last read for
`cache_ms` (2000). `enabled: false` is the same as `--no-ocr`.

When two controls fit "click <name>" equally ("Send, or Send?"), only those two controls get numbers
on screen; say the name or the number. Images stay in memory and the log keeps
counts and timings only, never the words. The NPU text recognizer (Windows AI) needs the app to be packaged, so for now
Windows OCR is used; the start-up lines say which.

### Field test and tuning

`docs/field-test.md` is a 100-command script across Notepad, Calculator, Word, PowerPoint,
Settings, File Explorer and Edge (numbers and grid included). After a run,

```
python scripts/field_report.py logs --last
```

prints how commands ended by where the clicked control's name came from (UI Automation, OCR, or a
control OCR named) and by match score, when and why OCR ran and how long it took, the questions asked
and the commonest failures. The script ends with what to change in `perception:`. Like the logs, it
holds counts and scores only, never words.

### Several commands in one breath

"click Delete and open Notepad": when one part asks first ("Delete?"), the parts after it wait for
your answer. Yes runs them in order; no, a new command, or the question timing out drops them. They
no longer run before the part that asked.

### The language model (optional)

A command the grammar does not know goes to the planning model, which plans it as steps. The app
prefers **Qwen3.5-4B**, which can also see the screen, and falls back to Qwen3-4B (text only) when
that is all the server has (`slm.tool_model` in `data/understand.yaml`). Either runs on the Intel
GPU in OpenVINO Model Server, expected at `%USERPROFILE%\ovms\ovms.exe` (2026.0 or newer for
Qwen3-4B; **2026.4 or newer for Qwen3.5-4B**). The app starts `scripts\ovms-gpu.ps1` by itself and
stops it when it ends. With no model everything else still works.

The script serves Qwen3.5-4B when `models\OpenVINO\Qwen3.5-4B-int4-ov` is there, else Qwen3-4B.
Run it once by hand to see which one it picks; when a model is missing it prints the one command
that downloads it. To get Qwen3.5-4B (a few GB):

```powershell
& "$env:USERPROFILE\ovms\ovms.exe" --pull --source_model OpenVINO/Qwen3.5-4B-int4-ov `
  --model_repository_path models --task text_generation --pipeline_type VLM_CB --target_device GPU `
  --tool_parser qwen3coder --reasoning_parser qwen3 --enable_prefix_caching true
powershell -ExecutionPolicy Bypass -File scripts\ovms-gpu.ps1
```

`-Model Qwen35` or `-Model Qwen3` forces one; `-Model Phi4` or `-Model Phi4Menu` serves Phi-4-mini,
which picks one command from a numbered menu instead of planning.

Two models (optional): `-Model Both` serves Qwen3-4B and Qwen3.5-4B from one port (about 5.8 GB of GPU
memory). With `slm.tool_model: qwen3-4b, qwen3.5-4b` the app plans from text on Qwen3-4B and sends
requests with a picture to `slm.vision.model` (Qwen3.5-4B). It is not the default: measured on
17 Dec 2026 it was mixed (faster for some commands, but Qwen3-4B planned "make the text bigger" wrongly).

### Talking and writing (chat)

With the language model running, one sentence can hold commands, a question and something to write
(`chat:` in `data/understand.yaml`; `enabled: false` turns it all off).

- **Questions and small talk** ("how are you", "what's the capital of France") are answered on the
  bar and nothing is done on the PC. The answer comes from the same model, with up to six earlier
  questions and answers (kept in memory only, forgotten after ten idle minutes; type `chat` in the
  console to see them, `chat clear` to forget them). It cannot look anything up live.
- **Writing** ("open Notepad and write a thank-you note for my birthday party") opens the app and
  types text the model wrote while it was opening. In Word and Outlook the title is a real Heading 1
  and lists are real lists; elsewhere it is plain lines. "scratch that" takes it out again.
- **Changing it** ("make it shorter", "more formal") rewrites the last written text if it is still in
  the window in front and was written in the last five minutes.
- **Who is being talked to.** Questions are answered with the talk key held and hands-free. With
  `chat.hands_free_needs_address: true`, a hands-free question is answered only when it starts with
  the address word (`chat.address_word`, default "computer"; "hey computer" and "ok computer" count
  too) or comes within eight seconds of the last answer; commands work as before. A held-back question is logged with `route.chat_held: true`. In
  dictation mode a question is typed, unless it starts with the address word.
- `type ...` still types the exact words said; only "write ..." asks the model to write.
- A question that the planner turns into nothing (or types back, or reads as a setting) is answered
  instead, and a hands-free question is sent to the model from speech confidence 0.3
  (`chat.question_min_confidence`) instead of 0.6. Run with `--log-words` to see in
  `logs\slm-prompts.txt` what the planner answered for each sentence; `slm.not_asked` in the log
  says why a sentence was not sent to it.
- Talk counts as a question as well as question words: greetings ("good morning", "hello"), "I want
  to know ...", "I'd like to know ...", "I wonder ...". Thanks do not ("thanks for the update" is
  said to people). When the remark check says "not a request" but the planner planned an answer,
  the answer is given and the steps are dropped.
- The planner's prompt has three kinds of parts: something to do on the PC, something said or asked
  to the assistant (`reply`), and text to write (`compose`). It is told what it just wrote in the
  window in front, for "make it shorter". The rules that used to fix its answer afterwards
  (`chat.repairs`) are off: on the chat bench they changed nothing.
- `slm.think` (off, capped, full) lets the planner think first. Measured 21 Dec 2026 on Qwen3.5-4B:
  no better, and 6 times slower capped (about 7.7 s); full thinking ran past 20 s. It stays off.
- **"Think more"** ("think harder", "think about it again", "computer, think more"): the last thing said
  is done again with the model thinking first, for up to 4096 tokens of thinking and five minutes
  (`chat.think_more_tokens`, `chat.think_more_timeout_ms`). A question that was answered is answered
  again (the earlier answer is named as one that may be wrong, and leaves the chat history). A sentence
  that failed, or had no question in it, is planned again with thinking on, and its answers think too.
  Written text is not thought over: say how to change it. The answer comes on the bar when it is ready;
  commands said meanwhile still work, as the thinking request does not hold the planner's one slot.
- **"Should I think more about it? Say yes."** follows on the bar when a plan could not be used, the
  model did not answer in time, a plan stopped part way, an answer failed, or a sentence said to the PC
  (talk key held, the address word, a question, an order) came to nothing. "yes" (or "sure", "go ahead",
  "think more") within 30 s thinks it over; "no" or anything else goes on (`chat.think_offer_s`, 0: never
  asks). A sentence that fails again after thinking is not offered again.
- **What was said just before.** The planner is told the last three sentences and what came of them
  (`"open notepad" - open app notepad; "who wrote hamlet" - answered`), so "type hello in it" knows what
  "it" is (`slm.recent_said`; 0 for only the last command, and only when the words say "it" or "that").

Benches: `planner --cases planner-chat.yaml` (and `planner-chat-heldout.yaml`), `speed` (how fast the
model writes: sets `chat.compose_timeout_ms`) and `compose` (30 writing requests checked by rules).

### Seeing the screen (vision)

With Qwen3.5-4B, a command the grammar does not know can be sent with a picture of the window in front.
By default (`slm.vision.mode: on_demand`) the picture goes only when it is needed: words that point at
how something looks ("the gear icon", "the blue tick", "top right"), a click on something that is no
control and no text on screen, or a question about the screen. Everything else ("open notepad and type
hello", "turn the volume up") is planned from text, 2-4 s faster; a click on words on screen is placed
from OCR with no model at all. The model can still ask to see (`look`), and a plan whose control is not
on screen is tried once more with the picture. `mode: always` sends it every time; `off` never.
Each control the numbers overlay would show has its number drawn on the picture, so the model can
say "click 14" for the paper-clip icon instead of guessing a name. It can also point at a spot with
no control (a canvas, a web page drawn without UI Automation), or answer a question about the
screen ("what's the subject of this email?"), which the bar shows. You can talk more naturally:
"reply to the one from Priya", "click the blue tick next to the file name".

- The picture stays in memory: it is never saved or logged. The log has its size and how long it took.
- A point is clicked only if the window has not moved and nothing covers the spot.
- When the picture cannot be taken in time (`vision.capture_timeout_ms`), the model plans from text as before.
- `--no-vision` turns it off for one run (as `mode: off`); `slm.vision.enabled: false` turns it off for good.
  The start-up line `Vision:` says whether it is on.

## How it works

| Block | What it does | Where |
| --- | --- | --- |
| 1 | Microphone, 16 kHz mono, in memory | `VoicePc.Audio`, `VoicePc.Platform.Windows` |
| 2 | Talk key or hands-free, Silero voice detection | `VoicePc.Activation` |
| 3 | End of an utterance: 300 ms of pause for commands, 800 ms for dictation | `VoicePc.Activation` |
| 4 | Speech to text: Parakeet TDT 0.6B v2, helped by the names on screen | `VoicePc.Recognition`, `Assistant.Speech.VoicePc` |
| 5 | Command or dictation? | `Assistant.Understand/Routing` |
| 6 | Command grammar, matching the names of controls | `Assistant.Understand/Commands` |
| 6b | Language model plan for what the grammar does not know | `Assistant.Understand/Assist` |
| 7 | Dictation: fillers, corrections, punctuation, numbers, lists | `Assistant.Understand/Dictation` |
| 8 | Intent bus: the one door to acting | `Assistant.Contracts/IntentBus` |
| 9 | Safety gate: run, ask first, or drop | `Assistant.Act/Safety` |
| 10 | Does it, then checks that it happened; one retry on another path | `Assistant.Act` |
| 11 | The Voice Island | `VoicePc.Bar`, `VoicePc.Feedback`, fed by `Assistant.Voice` |
| 12 | Reads the window in front and the installed apps; the numbers overlay | `Assistant.Act/Platform/Windows`, `Assistant.Voice/AppIndex` |
| 12b | Screen capture and OCR | `Assistant.Perception` |

`Assistant.Voice` is the program: it wires the blocks together. `VoicePc.Core` holds the speech
blocks' shared types, and `VoicePc.Routing` the app name index and focus tracking types.

Messages between blocks follow [contract/CONTRACT.md](contract/CONTRACT.md);
[CONTRACT-CHANGES.md](CONTRACT-CHANGES.md) lists what was added and why.

### What it asks about

It asks before closing a window, risky keys (Alt+F4, Delete), and buttons such as Send, Delete or Buy
(`risk_words`). A plan asks once, before its first risky step. Commands heard with a confidence
between 0.6 and 0.8 are asked about too; below 0.6 nothing happens.

## Settings: `data/`

| File | What |
| --- | --- |
| `commands.yaml` | The command phrases |
| `understand.yaml` | Thresholds, word lists, app names and styles, the model's settings |
| `formatting.yaml` | Dictation formatting: numbers, money, units, lists ("$500", "X1"), tech terms, modes per app |
| `settings-catalog.yaml` | Windows Settings pages it can open |
| `plan-examples.yaml` | Solved examples shown to the model |
| `suite.yaml` | The labelled test suite |

## Tests

```powershell
dotnet test Assistant.slnx
```

`src/Assistant.Harness` takes typed lines instead of speech, on a fake screen. It is for testing only.
Type `click send | 0.93`, or `:help`. This runs the labelled suite and writes `logs/suite-results.csv`:

```powershell
":suite" | dotnet run --project src/Assistant.Harness
```
