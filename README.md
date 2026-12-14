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
| `--yes-confidence <0-1>` | A spoken yes counts only at this confidence or more (default 0.8). |
| `--models <dir>` | Another models folder. |
| `--wav <file>` | Replay a 16 kHz WAV file instead of the microphone, then exit. |
| `--live-captions` | Live captions. Needs the FastConformer model (`get-models.ps1` without `-NoLive`); its licence terms are not settled, so it is off. |
| `--apps [name]` | List the installed apps it knows, or what one name opens, then exit. |
| `--log <file>` or `--log none` | The utterance log. Default `logs/voice-log.jsonl`: ids, confidences and timings, no words. |
| `--log-words` | Also log the words heard. Development only. |
| `--json`, `--pretty` | Also print the contract messages. |

While it runs you can type in its window: `slm [on|off]`, `apps [name]`, `act on|off`, `screen`,
`json on|off`, `hands-free on|off`, `help`, `quit`.

### The language model (optional)

A command the grammar does not know goes to Qwen3-4B, which plans it as steps. It runs on the Intel
GPU in OpenVINO Model Server (2026.0 or newer, expected at `%USERPROFILE%\ovms\ovms.exe`). The app
starts `scripts\ovms-gpu.ps1` by itself and stops it when it ends. With no model everything else
still works.

If the model is not downloaded yet, run the script once; it prints the one command that gets it
(about 2.3 GB):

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
| 12 | Reads the window in front and the installed apps | `Assistant.Act/Platform/Windows`, `Assistant.Voice/AppIndex` |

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
