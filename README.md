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
| `--ocr-measure` | Also read the window in front with OCR at the start of each utterance, and log how long it took and how much text it found (counts only, no words). For measuring. |

While it runs you can type in its window: `slm [on|off]`, `apps [name]`, `act on|off`, `screen`,
`ocr [x2]`, `json on|off`, `hands-free on|off`, `help`, `quit`.

### Numbers on screen

Say **show numbers** and every control it can act on in the window in front gets a number; say the
number ("5", or "click 5") to click it. The numbers go away after a click, when another app comes to
the front, or with **hide numbers**. While they are shown, the numbers stay on the same controls even
as the window is read again. They are drawn in a click-through window that never takes the focus and
is left out of screenshots.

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

When two controls fit "click <name>" equally ("Send, or Send?"), only those two controls get numbers
on screen; say the name or the number. Images stay in memory and the log keeps
counts and timings only, never the words. The NPU text recognizer (Windows AI) needs the app to be packaged, so for now
Windows OCR is used; the start-up lines say which.

### The language model (optional)

A command the grammar does not know goes to Qwen3-4B, which plans it as steps. It runs on the Intel
GPU in OpenVINO Model Server (2026.0 or newer, expected at `%USERPROFILE%\ovms\ovms.exe`). The app
starts `scripts\ovms-gpu.ps1` by itself and stops it when it ends. With no model everything else
still works.

If the model is not downloaded yet, run the script once; it prints the one command that gets it
(about 2.3 GB, into `models\OpenVINO\Qwen3-4B-int4-ov`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\ovms-gpu.ps1
```

If the server has no Qwen3-4B (`-Model Phi4` or `-Model Phi4Menu` serves Phi-4-mini), the model picks
one command from a numbered menu instead of planning.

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
| `formatting.yaml` | Dictation formatting: numbers, money, units, lists ("$500", "X1") |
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
