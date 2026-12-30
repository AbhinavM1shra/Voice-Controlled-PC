# Cue: control a Windows PC by voice

You speak; it runs commands ("open calculator", "click Send", "select all and make it bold") or
types what you said, with punctuation, lists and numbers formatted. Everything runs on this PC.
Microphone audio is never written to disk.

The app is called **Cue** since 30 December 2026. Before that it was "Voice control": older reports in `docs/`, the notes and the
pictures in `design/` still say so, and "quit voice control" is still what you say to end it.

## Run it

### What to install

| What | For | Where |
| --- | --- | --- |
| Windows 11 and a microphone | everything | |
| Git | cloning this repository | git-scm.com |
| .NET 10 SDK | building and running | dotnet.microsoft.com. A per-user install in `%USERPROFILE%\.dotnet` works too: use `scripts\run.ps1` (below). |
| Speech models, about 1 GB on disk | listening | `scripts\get-models.ps1` (below) |
| Optional: OpenVINO Model Server and Qwen3-4B (about 4 GB), on an Intel GPU | requests the grammar does not know | [The language model](#the-language-model-optional) |

The first build downloads NuGet packages, and the scripts download the models, so internet is
needed once. After that everything runs on this PC.

Download the speech models once (checked by SHA-256, into `models/`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoLive
```

Start:

```powershell
dotnet run --project src/Assistant.Voice
```

If `dotnet` is not on PATH (the SDK installed per user in `%USERPROFILE%\.dotnet`), the same with
options after the script name: `powershell -ExecutionPolicy Bypass -File scripts\run.ps1 --hands-free`.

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
| `--speech-model <name>` | Another recogniser than `speech.model` in `data/understand.yaml` for this run: `parakeet-unified-en-0.6b-int8` or `parakeet-tdt-0.6b-v2-int8`. |
| `--wav-held <file>` | The same, heard as if the talk key were held from start to end. |
| `--hear-files` | For tests: the app as in use, but it hears the WAV files given in its window with `hold <file>` (talk key held), `hear <file>` (hands-free) and `rest [seconds]`. It ends with exit code 3 as soon as somebody touches the mouse or the keyboard. |
| `--live-captions` | Live captions. Needs the FastConformer model (`get-models.ps1` without `-NoLive`); its licence terms are not settled, so it is off. |
| `--apps [name]` | List the installed apps it knows, or what one name opens, then exit. |
| `--log <file>` or `--log none` | The utterance log. Default `logs/voice-log.jsonl`: ids, confidences and timings, no words. |
| `--log-words` | Also log the words heard. Development only. |
| `--json`, `--pretty` | Also print the contract messages. |
| `--feedback` | Feedback mode for testing dictation: see [Feedback mode](#feedback-mode). Writes the dictated words to `demo/output/feedback/`. |
| `--no-ocr` | Never add OCR text to the controls commands can click (see "OCR (screen text)"). |
| `--no-vision` | Do not send the model a picture of the screen (see "Seeing the screen"). |
| `--ocr-measure` | Also read the window in front with OCR at the start of each utterance, and log how long it took and how much text it found (counts only, no words). For measuring. |
| `--gesture`, `--gesture=face`, `--gesture=mouse`, `--gesture=hands` | Gesture control: see [Gesture control](#gesture-control). Without it, nothing of it loads. |
| `--gesture-record` | With one of those: also write the gesture stream (numbers only, never images). |
| `--gesture-window` | With a camera mode: a live view of the camera, the hand's points and the gesture read, for testing (in memory only, hidden from screenshots). |

While it runs you can type in its window: `slm [on|off]`, `cache`, `apps [name]`, `act on|off`, `screen`,
`ocr [x2]`, `json on|off`, `hands-free on|off`, `history [clear]`, `vocabulary`, `chat [clear]`, `report`,
`restart`, `help`, `quit`, and with `--gesture` `vision`, `vision <command>` and `vision bench`. `restart` stops everything
and starts it again with the same options and what you switched since, for example after a change in `data/understand.yaml`.

### The app

The console above is for testing. The app has windows: Home, the settings, and an icon near the clock.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\app.ps1
```

Close its window and voice goes on; quit it from its icon. The app and the console can't run together. Its options, and where
it keeps its settings, are in [its README](src/Assistant.App/README.md).

### Feedback mode

`-- --feedback` is for testing dictation, and works in dictation mode only (say "dictation mode"
first: the app starts in command mode). As you dictate, a
panel at the bottom right shows the last five dictations, with the words the model was unsure of
in **red** (solid underline) or **yellow** (dotted underline). Hover over a word to see its
confidence. Click a word to select it in the app, then press 🗑 to delete it (through Block 10),
or ✗ or ✓ to mark it. You can also select words in the app and press **Ctrl+Alt+W** to mark them
wrong. Fixes made straight in the document are noticed too.

- Every dictation, and everything done to its words, goes to
  `demo/output/feedback/<session>.jsonl` (the console prints the name at the start). This file
  holds the words. Audio is never saved.
- Dictation the model is too unsure of, which is normally held back or dropped as noise, is typed
  in feedback mode. The panel shows it in grey italics, the log marks it `would_drop` with the
  reason, and `report` counts words and corrections with and without it. Each dictation is also
  decoded a second time without the on-screen names; a word that comes out differently is at least
  yellow.
- `report` prints the counts: words coloured, words corrected, how many of those were coloured,
  and how many were the last word heard. It is printed again at `quit`. Words that go with others
  in one edit (a select-all delete, a sent chat message) are logged as cleared and are not counted
  as corrections, and neither are the words of an address bar or search box once Enter or a website
  has used them up. `python tools/feedback-report/feedback_report.py` re-scores the session
  files at other thresholds.
- While a word clicked on the panel is still selected in the app, the panel says *Selected: say the
  right word, type it, or press Delete*. What you dictate next is typed over it: three words or fewer
  count as the correction and take over the old word's punctuation, a longer dictation is logged as
  overwritten and does not count. An edit that changes only punctuation is not a correction either.
- When a session is a run of the tester script ([demo/feedback-script-v2.md](demo/feedback-script-v2.md),
  Part A in `demo/feedback-script-v2.tsv`), `report` also prints the script totals: expected
  words, errors heard wrong and errors typed wrong, and how many misheard words were coloured.
  `python tools/feedback-report/score_script.py` lists each error. After a Block 7 change,
  `score_script.py --replay-text <session.jsonl>` types the words heard in that session again through
  Block 7 as it is now (no microphone, nothing typed anywhere) and lists what changed.
- `--extra-hotwords` (with `--feedback`; an experiment, off by default) adds the names in
  `hotwords.extra` in `data/understand.yaml` to the hotwords while dictating. The second decode stays
  without hotwords. `score_script.py --compare a.jsonl b.jsonl` then shows, for two runs of Part A,
  which errors are fixed and which are new, and whether the same audio was right without hotwords.
- Without a live run: `tools\feedback-report\make_script_audio.ps1` speaks Part A with a Windows Indian
  English voice into `recordings\script-v2\` (one WAV per line), and `Assistant.Voice --replay-audio
  <folder> <out.jsonl>`, with and without `--extra-hotwords`, takes the files through Blocks 2-7 and writes
  a session file to score or compare. A synthetic voice is clearer than a person: use it to check that a
  change does no harm, not to count errors.
- Before any delete or selection, the text in the app must still be exactly the word. If it is
  not, nothing happens and the panel says *text moved*.
- A long dictation (Block 2 cuts at 15-20 s) is cut between sentences in feedback mode, and the
  rest goes into the next one: a cut inside a sentence lost the words next to it. The model's own full
  stops show where a sentence ends, so steady speech without pauses works too. The log has each
  dictation's audio length, the limits, and what was moved (`audio_ms`, `audio_carried_out_ms` ...).
- Settings: `feedback:` in `data/understand.yaml` (red and yellow thresholds, how many
  dictations to show, the hotkey). Script for testers: [demo/feedback-demo.md](demo/feedback-demo.md).

### Dictation

- **Command mode from the start.** The app starts in command mode, in a text box too, and switches
  only when you say "dictation mode" or "command mode" ("default mode" goes back to command mode).
  The mode you said stays when you move to another app or field. "literal ..." still types its words
  in command mode. So does "type ...", up to a key or button that follows: "type hello and press enter". `routing.mode_follows_focus: true` in `understand.yaml` brings back the old way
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

### Said in your own words

Common commands are read from the words themselves, at once and without the language model, in many wordings:

| About | For example |
| --- | --- |
| Scrolling | "scroll down", "scroll down a lot", "scroll to the bottom", "page up" |
| Windows | "close chrome", "make this window bigger", "close without saving", "show the desktop", "snap left", "go back to the last window" |
| Tabs and pages | "open a new tab", "go to tab 3", "close the gmail tab", "reload this page", "find budget on this page" |
| What is on the screen | "click sign in", "open the first video", "type cat videos in the search box", "change the scale to 150 percent" |
| Editing | "delete the last word", "copy this line", "delete this paragraph", "replace cat with dog", "make this bold", "undo the last three changes" |
| Playing | "pause", "next song", "skip the ad", "full screen", "skip ahead ten seconds" |
| The PC | "it's too loud", "set the brightness to 40 percent", "turn on night light", "open downloads", "lock the screen" |
| Questions | "what time is it", "how much battery is left", "what's the volume", "what's the weather tomorrow" |
| Notes | "take a note", "make a note that the rent is due" |
| Email | "check my email", "open the email from Asha", "reply saying I will be there", "forward this to Ravi", "back to the inbox" |
| WhatsApp | "tell Asha I will be late", "message Ravi on WhatsApp", "reply to Asha saying ok" |
| VS Code | "go to the terminal", "go to definition", "next error", "split the editor", "save all" |

**Several orders** in one sentence are done one after the other: "select everything and copy it", "save this and close it",
"open the first email and archive it". Up to eight (`chain.max_commands` in `understand.yaml`; 1 turns it off). When one of
them cannot be read, the whole sentence goes to the language model.

What is only polite is left out: "could you close this window for me, please". What it cannot read like this goes to the
language model. Text to write needs a place for it: on the desktop or a web page a new page in Notepad is opened first.
**Sending** a message or an email is always asked about first. A window that shows its buttons late (Outlook, WhatsApp)
is waited for, up to ten seconds. In an address bar, a search box or a file name no full stop is added.

### When it is not sure

- With the talk key held, a command heard unsurely is asked about ("Open Chrome? Say yes or no.") instead of dropped.
- Words that are no command but sound like one are asked about too: "goes this stab" for "close this tab", "show all
  winners" for "show all windows". Scrolling, sound, brightness and the numbers just run. `thresholds.misheard_ask_from: 1`
  in `understand.yaml` turns this off.
- When nothing happens, the bar says why.

### The window it runs in

- Started in a terminal window, it takes what you say there for the window behind it, which comes to the front.
- Started in VS Code, it types and presses keys only while the cursor is not in a terminal: they would land in its own.
  The bar says so. A terminal window of its own is the better place.
- **Switch to** also takes a window by words of its title, or a tab of the browser in front: "switch to quarterly report".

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
GPU in OpenVINO Model Server. The app starts `scripts\ovms-gpu.ps1` by itself and stops it when it
ends. With no model, or no Intel GPU, everything else still works: only exact commands then.

It needs an Intel GPU (Arc, or the graphics built into Core Ultra) with a current Intel graphics
driver. To install the server once:

1. Install the Microsoft Visual C++ Redistributable (x64), as the server's docs ask.
2. Download the Windows zip of OpenVINO Model Server (2026.0 or newer for Qwen3-4B, **2026.4 or newer
   for Qwen3.5-4B**; 2026.5 is the one tested) from
   https://github.com/openvinotoolkit/model_server/releases.
3. Unzip it so that the server is at `%USERPROFILE%\ovms\ovms.exe` (elsewhere: pass `-Ovms <path>`
   to `scripts\ovms-gpu.ps1`).

The script looks for models in `models\` and in `%USERPROFILE%\ovms-models`, and serves the first of these
that is there: Qwen3.5-4B (`OpenVINO/Qwen3.5-4B-int4-ov`), Qwen3-4B in int8 (`OpenVINO/Qwen3-4B-int8-ov`,
about 4 GB), Qwen3-4B in int4 (`OpenVINO/Qwen3-4B-int4-ov`, about 2.3 GB). Run it once by hand to see which
one it picks; when a model is missing it prints the one command that downloads it. To get Qwen3.5-4B
(about 3 GB):

```powershell
& "$env:USERPROFILE\ovms\ovms.exe" --pull --source_model OpenVINO/Qwen3.5-4B-int4-ov `
  --model_repository_path models --task text_generation --pipeline_type VLM_CB --target_device GPU `
  --tool_parser qwen3coder --reasoning_parser qwen3 --enable_prefix_caching true
powershell -ExecutionPolicy Bypass -File scripts\ovms-gpu.ps1
```

`-Model Qwen35`, `-Model Qwen3Int8` or `-Model Qwen3` forces one; `-Model Phi4` or `-Model Phi4Menu` serves
Phi-4-mini, which picks one command from a numbered menu instead of planning.

int4 answers sooner than int8 but, with the older planner (`slm.planner: v1`), planned right far less often: on
the 17 sample requests in `scripts\slm-test-sentences.txt`, asked 10 times each, int8 was right 82% of the
time and int4 42%. `scripts\test-slm.ps1` sends a request straight to the model and shows its steps; with
`-File scripts\slm-test-sentences.txt -Repeat 10` it repeats that measurement.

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
- **"Think more" is off since 28 Dec 2026** (`chat.think_more_tokens: 0`), and nothing offers it: in a live test it thought
  three times, for 12 to 49 s, and nothing came of it ([docs/live-test-2026-12-28.md](docs/live-test-2026-12-28.md)). The
  next two points say how it works when it is turned on.
- **"Think more"** ("think harder", "think about it again", "computer, think more"): the last thing said
  is done again with the model thinking first, for up to 4096 tokens of thinking and five minutes
  (`chat.think_more_tokens`, `chat.think_more_timeout_ms`). A question that was answered is answered
  again (the earlier answer is named as one that may be wrong, and leaves the chat history). A sentence
  that failed, or had no question in it, is planned again with thinking on, and its answers think too.
  Written text is not thought over: say how to change it. The answer to a question comes on the bar when it is
  ready, and commands said meanwhile still work. A request holds everything up while it is thought over, so it gives up
  after 30 s (`chat.think_more_steps_ms`), and at once when something else is said.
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

**How big its cache is.** The server keeps the numbers it worked out while reading the last prompts, so that it
does not read the same instructions again. Each run writes the size of that cache to `logs/cache/`
(numbers only, no words; not with `--log none`):

| File | What is in it |
| --- | --- |
| `sessions.csv` | One line per run, written when the app closes: how long it ran, requests, tokens read and reused, and the cache, the server's RAM and the app's RAM at the start, at the most and at the end. |
| `<session>.csv` | One run over time: a line every 30 s and one at the close. |

If the app is killed (its window closed), the run's own file stays and its line in `sessions.csv` is added at the
next start. Type `cache` while the app runs to see the size now. The text itself cannot be read back from the cache;
to see what was sent, run with `--log-words` (development only), which writes the changing part of each prompt to
`logs/slm-prompts.txt`.

### Gesture control

Point with your head, act with a face or hand gesture, or say "click this" about what you point at. It runs
only when started with `--gesture`; without the flag no camera, model, thread or command of it loads.
Gestures and pointing become intents on the intent bus (Block 8), so Block 9 asks about them and Block 10
does them exactly as for speech. Speech comes first: face gestures wait while anyone speaks, and all
gestures wait a moment after you type or use the mouse yourself.

| Flag | What runs |
| --- | --- |
| (none) | Nothing new. |
| `--gesture=mouse` | "click this", "open this", "what is this", "click here", "drag this here"... said while pointing with the mouse. No camera. |
| `--gesture` (or `--gesture=all`) | The camera, the head pointer, face gestures, two quick blinks to click, pointing with the head, and the hand gestures of `--gesture=hands` at the pointer the head moves. Plain `--gesture` has the hands since 21 Dec 2026. |
| `--gesture=face` | `--gesture` without the hand gestures (what plain `--gesture` was until 21 Dec 2026). |
| `--gesture=hands` | The camera and hand gestures only, at the mouse pointer. No head pointer, no calibration, no face gestures: the mouse stays yours, and gestures work a few seconds after start. |
| `--gesture-record` | With one of those: also write the numbers-only gesture stream to `demo/output/vision/` (for tests). |
| `--gesture-window` | With `--gesture`, `--gesture=face` or `--gesture=hands`: a small window, bottom right, with the camera's picture (mirrored), the hand's 21 points (fingers green when read as up), each finger's number, what the gestures make of the hand, the last gesture, and why gestures are held back (the key or mouse move, by name: shown only here, never logged). For testing. The picture stays in memory, is never saved and the window is left out of screenshots and screen sharing. It never takes the focus, so gestures act on the apps under it; close it to hide it. |

**Privacy.** Camera frames stay in memory, are never written to disk and never leave the process. No face
images or face embeddings are kept anywhere; the logs hold numbers only. The start line says
`Camera on. No images are saved.` The head and gesture calibration is stored encrypted for your Windows
account (DPAPI) in `%LOCALAPPDATA%\VoiceAccess\vision-profile.dat`.

**Models.** Download the MediaPipe face and hand models once (Apache 2.0, checked by SHA-256, into
`models\vision\`; see [docs/models.md](docs/models.md)):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\get-vision-models.ps1
```

They run in this process with OpenVINO, on the NPU (else the GPU). Two of the face and hand models do not run
on the CPU, so a PC needs a working NPU or GPU for the camera. Measured speed and latency:
[docs/vision-measurements.md](docs/vision-measurements.md).

**Calibration.** The first time the camera runs, calibration starts by itself: look at each blue dot until its
ring is full (the centre, then the four corners), then rest your face and make each face gesture as the middle
of the screen says. Say "calibrate" to do it again. Until then the pointer uses default ranges.

**Gestures** (the defaults):

| Gesture | Hold | Does |
| --- | --- | --- |
| Raise eyebrows | 400 ms | click the outlined control (or the spot, if the pointer is still) |
| Blink twice, quickly (`--gesture`, `--gesture=face`) | two blinks within 0.6 s | the same click. One blink, a slow pair or eyes closed for longer do nothing. Ordinary blinking clicked nothing in 157 s of recording (`face.double_blink`) |
| Mouth to your left | 500 ms | right click |
| Mouth to your right | 500 ms | double click |
| Open mouth, silently | 600 ms | pause or resume the head pointer |
| Smile | 700 ms | listen for one sentence without the talk key |
| Tilt head right / left | 500 ms | scroll down / up at the pointer, again every 0.4 s while tilted |
| Open palm | | nothing on its own since 21 Dec 2026: an open hand is the four-finger hold |
| Thumbs up / down (`--gesture`, `--gesture=hands`) | 500 ms | yes / no to Block 9's question. A question about a risky control (Send, Delete, Pay...) or risky keys wants a spoken yes: a thumbs up gets "Say yes for this one." One hold gives one answer |
| Thumbs up / down with no question open (`--gesture`, `--gesture=hands`) | 500 ms | volume up / down 2%, again every 150 ms while held. The thumb must be clearly out and the four fingers folded. Up while muted turns the sound on; down stays muted. A hold is for one thing only: a thumb already up when a question comes does not answer it (lower it, show it again), one that has answered does not go on to the volume, and for 2 s after a question goes a thumb does nothing. `hands.volume`, `volume_*` (22 Dec 2026) |
| Little finger alone up, the thumb tucked in (`--gesture`, `--gesture=hands`) | 1 s | mute, or sound again, once a hold (`hands.mute_hold_ms`, 0: off) |
| Pinch (`hands.pinch_with_mouse: true` only) | 150 ms | click at the pointer; held 600 ms: mouse down, move the pointer, open the hand: mouse up (drag). Off by default: hands at the keyboard read as pinches. |
| One finger (the index) pointing up / down (`--gesture`, `--gesture=hands`) | 370 ms | scroll up / down at the pointer, a notch every 180 ms while it points that way, every 70 ms after 1.5 s. Within 35° of straight. Fold it to stop. Sideways it does nothing (`one_finger: false` turns it off) |
| Two fingers (index and middle) held pointing up / down (`--gesture`, `--gesture=hands`) | 920 ms | the top / the end of the page (Ctrl+Home / Ctrl+End) in the window you are working in, once a hold; again after 0.5 s out of it. Within 35° of straight. `hands.page_hold_ms`; 0 makes two fingers scroll as one does (as until 22 Dec 2026) |
| The index finger alone wagged (bent forward and straightened, about 3 times a second, the hand still) (`--gesture`, `--gesture=hands`) | 4 strokes | scroll at the pointer, a notch a stroke: the fingertip up scrolls up, the fingertip pointing down (straight or sideways-down; the hand need not turn right over) scrolls down. The way is where the finger points when straightest. Keep the hand as close as for up: far away, a down-wag is too small to see. Settings `hands.wag*` (21 Dec 2026, from the user's recording) |
| Two fingers pointing right / left (`--gesture`, `--gesture=hands`) | 920 ms | the next tab (Ctrl+Tab) / the tab before (Ctrl+Shift+Tab), again every second while they point. Two fingers only |
| Three fingers (index, middle, ring; little finger down): rest, then swipe right / left (`--gesture`, `--gesture=hands`) | 120 ms + 200 ms still | the next app (Alt+Tab) / the app before (Alt+Shift+Tab). 0.35 palm-widths from where the hand rested, within 0.8 s. Three fingers only (four held up and drifting is no swipe). The way back does not count: the opposite swipe waits 2 s. No swipe with the fingers pointing down (a hand turning over) |
| Four fingers (little finger straight too) held straight up / pointing down (within 40°), still (`--gesture`, `--gesture=hands`) | 920 ms | Task View (Win+Tab) / the desktop (Win+D). Once a hold; again after 0.5 s out of it (three fingers, the hand down). Pointing down they count at a lower line (they read lower) |
| Thumb out, the other four folded, pointing left / right (45° or more from up or down) (`--gesture`, `--gesture=hands`) | 920 ms | back (Alt+Left) / forward (Alt+Right), as in a browser. Once a hold; again after folding the thumb 0.5 s. Thumb up / down stay yes / no |
| Rock sign: index and little finger up, middle and ring folded (`--gesture`, `--gesture=hands`) | 1 s | copy (Ctrl+C), once a hold (`hands.copy_paste`, `copy_hold_ms`) |
| "Call me" sign: thumb and little finger out, the other three folded (`--gesture`, `--gesture=hands`) | 1 s | paste (Ctrl+V), once a hold; not read as a thumbs up (`paste_hold_ms`) |
| L: index finger up, thumb stretched out; hold, then open or close the gap (`--gesture`, `--gesture=hands`) | 0.7 s | zoom in / out at the pointer (Ctrl+wheel), a notch every 0.15 palm lengths. Every opening zooms in, every closing zooms out (opening and closing quickly cancel out: pause between). The zoom lasts while the index stays up, the gap closed too. Only in windows whose app or title contains a name in `hands.zoom_apps` (default `Maps`, `Photos`): a browser page would zoom whole, so elsewhere it is held back and said once. The finger does not scroll while the L is held |

With the hand gestures on the console says what the camera sees of your hand as it changes ("Hand: two fingers up",
"Hand: open palm (0.93)", "Hand: no hand in view"), so you can see at once whether a pose is recognised.

**Your own keyboard and mouse come first.** After a key, a mouse button or a mouse move, face gestures wait 1 s
(`face.quiet_after_input_ms`) and hand gestures 1.5 s (`hands.quiet_after_input_ms`). A key or button down for
`stuck_key_ms` (3000) counts as stuck: it no longer holds gestures back until it is released, and the console says
once "Key 0x.. seems stuck; ignoring it." Other keys and the mouse still do. All three are under `gesture:` in
`data/understand.yaml`.

**Voice commands** (said alone): "camera on" / "camera off" (also **Ctrl+Alt+X**),
"gestures on" / "gestures off", "pointer on" / "pointer off" (also "start pointing", "stop pointing" and "use the
mouse"), "recenter", "calibrate", "dwell on" / "dwell off" (a click after resting on a control for 1 s). What the speech
model often makes of the "off" ones ("pointer of") counts, too, while the thing is on (`near_matches`). Pointing phrases: "click this", "double click this", "right click this", "open this",
"select this", "what is this", "close that", "click here", "scroll here", "scroll up here",
"drag this here". The camera turns itself off after 5 minutes with no face.

**Changing gestures.** `data/gestures.yaml` holds the voice command phrases, the pointing phrases and the face
gestures: for each face gesture its `signal` (MediaPipe blendshape names averaged, or `head_roll` in degrees),
`neutral` and `max` before calibration, its `action` (`click`, `right_click`, `double_click`,
`toggle_pointer`, `listen`, `scroll_down`, `scroll_up`), the `label` shown when it fires and the calibration
`prompt`. Give a gesture another action by changing `action`; leave one out by deleting it. Every number
(hold times, thresholds, the pointer's steadiness, snap radius, dwell time, frame-rate step-downs) is in the
`gesture:` section of `data/understand.yaml`; a hold time for each face gesture there must match
`gestures.yaml`. If the head pointer still shakes, raise `pointer.steadiness` (0.5) to 0.6 or 0.7; if it feels slow, try 0.4.
A wrong name or value stops the start with a message saying which. The demo script is
[demo/vision-demo.md](demo/vision-demo.md).

## How it works

| Block | What it does | Where |
| --- | --- | --- |
| 1 | Microphone, 16 kHz mono, in memory | `VoicePc.Audio`, `VoicePc.Platform.Windows` |
| 2 | Talk key or hands-free, Silero voice detection | `VoicePc.Activation` |
| 3 | End of an utterance: letting the talk key go, or a pause of 1.2 s with it held, 0.7 s hands-free, 0.8 s in dictation, 2.5 s after "and" or "to" (`pauses`) | `VoicePc.Activation` |
| 4 | Speech to text: Parakeet Unified 0.6B, else TDT 0.6B v2 ([why](docs/speech-model.md)), helped by the names on screen | `VoicePc.Recognition`, `Assistant.Speech.VoicePc` |
| 5 | Command or dictation? | `Assistant.Understand/Routing` |
| 6 | Command grammar, matching the names of controls | `Assistant.Understand/Commands` |
| 6b | What the grammar does not know: read from the words (`PlainWords`, `WebWords`), else planned by the language model | `Assistant.Understand/Assist` |
| 7 | Dictation: fillers, corrections, punctuation, numbers, lists | `Assistant.Understand/Dictation` |
| 8 | Intent bus: the one door to acting | `Assistant.Contracts/IntentBus` |
| 9 | Safety gate: run, ask first, or drop | `Assistant.Act/Safety` |
| 10 | Does it, then checks that it happened; one retry on another path, but words that may have arrived are never typed twice | `Assistant.Act` |
| 11 | The Voice Island in the console; the status bar in the app | `VoicePc.Bar`, `VoicePc.Feedback`; `Assistant.Bar`, `Assistant.Bar.Facts`; both fed by `Assistant.Engine` |
| 12 | Reads the window in front and the installed apps; the numbers overlay | `Assistant.Act/Platform/Windows`, `Assistant.Engine/AppIndex` |
| 12b | Screen capture and OCR | `Assistant.Perception` |

`Assistant.Engine` wires the blocks together. Two programs run on top of it: `Assistant.App`, the app with its windows (their look is in
`Assistant.Theme`), and `Assistant.Voice`, the console. `Assistant.Feedback` is feedback
mode's panel, hotkey, and tracking of dictated words in the document (used with `--feedback`; the tracking also by the app's dictation panel). `VoicePc.Core` holds the speech
blocks' shared types, and `VoicePc.Routing` the app name index and focus tracking types.
`Assistant.Vision.Core` (logic, no Windows calls) and `Assistant.Vision` (camera, models, cursor, overlay) are
gesture control, loaded only with `--gesture`.

Messages between blocks follow [contract/CONTRACT.md](contract/CONTRACT.md);
[CONTRACT-CHANGES.md](CONTRACT-CHANGES.md) lists what was added and why.

### The engine, for any program

Everything above runs in `src/Assistant.Engine`, a library without a console. A program starts it like this
([RealVoice.cs](src/Assistant.App/Engine/RealVoice.cs) is how the app does it):

```csharp
using Assistant.Voice; // the engine kept the console's namespace

var engine = new VoiceEngine(new VoiceOptions { HandsFree = true }, new EngineHost { Print = line => log.Add(line) });
engine.Changed += () => Show(engine.State, engine.Problem);   // any thread; Problem says in plain words what is wrong
engine.BarClosed += () => Quit();                             // the bar's X: you decide what it means
await engine.StartAsync();                                    // it listens; throws when it can't, and has stopped again
engine.SetActing(false);                                      // also SetHandsFree, SetLongerRequests, SetPaused, ShowBar
var silent = await engine.CheckAsync();                       // after the PC slept: "the microphone", or empty when all answer
await engine.DisposeAsync();                                  // stops everything; to start again, make a new engine
```

`Print` gets every line the console would show, from any thread. Run one engine at a time. `EngineHost.Window` tells it about
your program's main window, so that it can be used by voice. The build copies `data/` and the model server's script next to
your program; the program should ask Windows for per-monitor DPI (v2) in its manifest. Numbers, dates and the order of words
in the engine never follow Windows' regional settings (`CultureTests` checks the compiled code).

The user's own words, corrections, phrases, short names for apps and the list of what was said are in one `UserFiles`. A
program that shows them, or makes more than one engine, gives each engine the same one (`EngineHost.Files`); without it the
engine makes its own. [The app's README](src/Assistant.App/README.md) says what is in each file.

A program can bring a status bar of its own (`EngineHost.Bar`), which then gets everything that the console's bar gets, and more
(`Assistant.Bar.Facts`), and a list of what was dictated and where it stands (`EngineHost.Dictated`). The app does both.

`tools/console-check/console_check.py` records what the console does (flags, a start with every typed command, clips from
`recordings/`) and compares two builds, for changes that must not be noticed.

### What it asks about

It asks before closing a window, risky keys (Alt+F4, Delete, Windows+L), shutting down or restarting, and buttons such as
Send, Delete or Buy (`risk_words`). A key pressed for you from a button (the feedback panel's 🗑) does not ask: the
click is the yes. A plan asks once, before its first risky step. Commands heard with a confidence
below 0.6: see "When it is not sure".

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
