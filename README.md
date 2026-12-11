# Part 2: Understand

Turns recognised speech (`speech.final`) plus the screen (`screen.snapshot`) into a
`mode.decision` and an `intent`, per the frozen contract in [contract/](contract/CONTRACT.md)
(version 1). Pure .NET with no Windows APIs, so it builds and tests on any OS.

| Project | What |
| --- | --- |
| `src/Assistant.Contracts` | Records and enums for every contract message, `ContractJson` (exact wire format), `ISpeechSource`, `IScreenModel`, `IClock`, and an examples.json loader and diff |
| `src/Assistant.Understand` | Block 5 `Routing/ModeRouter`, Block 6 `Commands/CommandEngine`, Block 6b `Assist/SlmEscalation` (SLM behind `ILanguageAssist`), Block 7 `Dictation/DictationEngine` and `ListStateMachine`, `UnderstandPipeline` |
| `src/Assistant.Harness` | Console harness with `FakeSpeechSource` and `FakeScreenModel`; `Bench` for `data/bench.yaml` |
| `tests/Assistant.Understand.Tests` | xUnit. Examples A-F come from examples.json; every produced message is validated against contract.schema.json |
| `data/` | `commands.yaml` (command patterns) and `understand.yaml` (thresholds, word lists, app styles, escapes, pause length) |

```powershell
dotnet test
dotnet run --project src/Assistant.Harness
Get-Content demo/block6-demo.txt | dotnet run --project src/Assistant.Harness
Get-Content demo/block7-demo.txt | dotnet run --project src/Assistant.Harness
Get-Content demo/modes-demo.txt | dotnet run --project src/Assistant.Harness
Get-Content demo/try-it.txt | dotnet run --project src/Assistant.Harness
```

In the harness, type `click send | 0.93`, or `c c close this | 0.81 | hands_free | stammer`
(`word:0.86` sets one word's confidence; ` / ` is a pause and gives the words timings),
`:app word`, `:list numbered`, `:field off` (no text field: command mode), `:example C`, `:help`.
Block 6b: `:slm status`, `:slm on|off`, `:bench` (runs `data/bench.yaml`).

The full test suite, `data/suite.yaml` (128 cases over grammar, dictation, modes, lists, the SLM
and the Block 5 ports), runs with `:suite`: every case with the SLM and grammar only, written to
`demo/output/suite-results.csv` (one row per case: expected, got, why it missed, the model's pick).

```powershell
":suite" | dotnet run --project src/Assistant.Harness
```

## Full pipeline: Blocks 1 to 12

The main path is his Blocks 1-4 -> Part 2 (Blocks 5, 6, 6b, 7) -> Block 8 -> Block 9 -> Block 10. Block 12
feeds Part 2 the screen and Block 4 the names on it, and Block 11 is told what happened.
`Assistant.Voice` runs all of it in one process on the real desktop. "His" is the partner's
repo, [Voice-Controlled-PC](https://github.com/AbhinavM1shra/Voice-Controlled-PC), a git
submodule at `external/voice-controlled-pc` pinned to 4a4537b and never edited here. His
"Layer N" is our Block numbering as in [docs/requests-for-voicepc.md](docs/requests-for-voicepc.md).

| Block | What it does | Repo | Project (classes) |
| --- | --- | --- | --- |
| 1 | Audio capture: the microphone (WASAPI), 16 kHz mono, 32 ms frames, a RAM ring buffer | his | `VoicePc.Audio`, `VoicePc.Platform.Windows` (`WasapiSpeechCapture`) |
| 2 | Activation and voice activity: talk key (Right Shift) or hands-free, Silero VAD | his | `VoicePc.Activation` (`ActivationController`, `SileroVad`), `VoicePc.Platform.Windows` (`TalkKeyHook`) |
| 3 | End of utterance: 300 ms of pause in command mode, 800 ms while dictating; Part 2 sets the mode | his | `VoicePc.Activation` (`Endpointer`, `ListeningHost`) |
| 4 | Recognition: Parakeet TDT 0.6B v2 with hotwords (the screen's names, command phrases, app names) -> `speech.final`; a boosted decode that comes back unsure is checked without hotwords (`HotwordRecheck`, see "Field test") | his, mapped here | `VoicePc.Recognition` (`RecognitionHost`, `SherpaOfflineRecognizer`); `Assistant.Speech.VoicePc` turns his events into contract messages ([docs/voicepc-mapping.md](docs/voicepc-mapping.md)) |
| 5 | Mode router: command or dictation, four checks, pause rule, chains | this | `Assistant.Understand` (`Routing/ModeRouter`, `UnderstandPipeline`) |
| 6 | Command engine: phrases -> intents, control matching, recovery commands | this | `Assistant.Understand` (`Commands/CommandEngine`, `UnderstandPipeline`) |
| 6b | SLM escalation for a command-mode kind none (optional) | this | `Assistant.Understand` (`Assist/SlmEscalation`, `OpenVinoAssist`) |
| 7 | Dictation: fillers, repeats, self-corrections, lists | this | `Assistant.Understand` (`Dictation/DictationEngine`, `ListStateMachine`) |
| 8 | Intent bus: the one door to Block 9 for every source; `intent_id`s, publish order, observers (see [Block 8](#block-8-intent-bus)) | this | `Assistant.Contracts` (`IntentBus`, `IIntentRunner`); Part 2 draws its ids from it (`Sequence(bus.NextId)`) |
| 9 | Safety gate: drop, ask first, or run | this | `Assistant.Act` (`Safety/SafetyGate`) |
| 10 | Action executor: UI Automation, keyboard, apps; one `action.result` per intent | this | `Assistant.Act` (`Execution/Executor`, `Handlers/*`) |
| 11 | Feedback: `action.result.say` keys as words; his status bar | this sends the keys and feeds his bar; his bar draws it | `Assistant.Act` fills `say`; the consoles print "Block 11 would say". `Assistant.Voice` hosts his bar (`VoicePc.Bar`'s `FeedbackBar`, a WPF library since 4a4537b) on its own UI thread in the same process. `BarFeed` turns his Blocks 1-4's events, Part 2's decisions and mode, and Block 8's intents and results into his events; its stop and mode buttons come back as Block 8 intents (`source: pointer`); its ? panel lists Part 2's grammar (`BarHelp`) ([docs/requests-for-voicepc.md](docs/requests-for-voicepc.md)) |
| 12 | Screen and context: focused app, field and controls -> `screen.snapshot`; focus changes; the installed-app index | this, with his parts | `Assistant.Act` (`Platform/Windows/LiveScreenModel`, the Part 3 stand-in); `Assistant.Voice` (`AppIndex`) over his `StartMenuApps` and `AppNameIndex`; his `FocusWatcher` |

Projects in this repo beyond Part 2: `Assistant.Act` (Blocks 9 and 10, and the screen read),
`Assistant.Act.Try` (one action by hand), `Assistant.Live` (typed lines through Blocks 5-10),
`Assistant.Speech.VoicePc` (his Blocks 1-4 behind `ISpeechSource`) and `Assistant.Voice` (the
whole path, spoken). The Windows ones target `net10.0-windows`; `Assistant.Contracts` and
`Assistant.Understand` reference none of them and use no Windows APIs.

### Run it

Needs Windows 11, the .NET 10 SDK, a microphone and about 1 GB free for the models.

```powershell
git submodule update --init external/voice-controlled-pc
```

```powershell
powershell -ExecutionPolicy Bypass -File external\voice-controlled-pc\scripts\get-models.ps1 -NoLive
```

```powershell
dotnet run --project src/Assistant.Voice
```

The models script is his. It downloads, and SHA-256 checks, into
`external/voice-controlled-pc/models`:

- Silero VAD 6.3 (MIT), used by Block 2.
- Parakeet TDT 0.6B v2 int8 (CC-BY-4.0, about 480 MB), used by Block 4.

`-NoLive` skips FastConformer streaming (about 450 MB). That model is used only for live
captions (`--live-captions`), which are off until its NVIDIA NGC terms are settled.
`--models <dir>` or `$env:VOICEPC_MODELS` points elsewhere.

Hold Right Shift while you speak, or start with `--hands-free` (a double tap of the talk key
toggles it). Options:

| Option | Effect |
| --- | --- |
| `--talk-key <key>` | Use another talk key, for example F9. |
| `--no-act` | Stop after Part 2. |
| `--wav <file>` | Replay a 16 kHz WAV file instead of the microphone, then exit. |
| `--log <file>` or `--log none` | Set the utterance log; the default is `demo/output/voice-log.jsonl`. It holds ids, routes, confidences, timings and lengths, and no words. |
| `--log-words` | Add the words heard to that log. Development only. |
| `--yes-confidence <0-1>` | Block 9: a spoken yes to a question counts only at this speech confidence or more (default 0.8). A no counts at any confidence. |
| `--apps [name]` | Block 12: list the installed apps it knows, or what one name starts, then exit. |
| `--json` | Also print the contract messages (`speech.final`, `mode.decision`, `intent`, `action.result`) under each block's line. |
| `--pretty` | `--json`, indented. |
| `--no-bar` | No status bar. By default his bar (Block 11) sits at the top of the screen, as Voice Access does: what was heard, what runs and how it went, Block 9's questions, the mode, and stop, mode and microphone buttons. Never with `--wav`. |

| `--slm` | Block 6b: check the model (starting it if it is not running), ask it a test question, then exit. |
| `--no-slm-start` | Block 6b: do not start the model server when it is not running. |

While it runs, type in its window and press Enter (the `:` is optional, and `;` counts as one,
since Right Shift, the talk key, is swallowed while held): `slm [on|off]` (is Block 6b's model
answering? asks it a test question), `apps [name]` (what an app name starts), `act on|off`,
`screen`, `json on|off`, `hands-free on|off`, `help` or `quit`. The bar's close button ("Close
voice control") quits too, as in his own bar app: the microphone, the talk key and a model server
this console started all stop (2026-12-09; before, the console carried on without the bar).

Each utterance prints one line per block (2026-12-09), so you can see where it went:

```text
#4 heard "open calculator" confidence 0.96 ...
  screen: Explorer "Downloads", no text field, 41 controls, ...
  Block 5   command (known phrase yes, valid here yes, said alone yes, confident yes)
  Block 6   open_app app=calculator, confidence 0.96
  Block 6b  not asked: the grammar matched
  Block 9/10 done: open_app (checked: it changed, by shell)
```

Block 6b's line says why the model was not asked ("dictation, not a command", "the model is not
running", "speech confidence 0.55 is below slm.min_confidence 0.60", ...), what it picked, or why
its answer was not used. At start-up a `Block 6b model:` line says whether the model answers, and
a line appears whenever it starts or stops answering (checked every 5 s); each time it comes up it
is asked a test question ("What is 2 + 3?") and the line gives its answer and the time it took.
It is then sent one long warm-up question, a made-up menu as long as a full screen's (about 1500
tokens). A freshly started GPU server is slow on its first long question only: 1433 ms for a
1060-token menu it had never read, then 550-700 ms for each new one. Met during speech, that put
the first pick on a VS Code screen past `slm.timeout_ms` (1.5 s, `slm_unavailable`); after the
warm-up the first new screen took 653 ms. A screen read that
fails because an element vanished mid-read (a page loading) is read once more, then falls back to
the focused app and field, so the words still reach Block 5 instead of being dropped.

The SLM (Block 6b) is optional: with no model server running everything works grammar-only.
When nothing answers at `slm.openvino_endpoint` and that is this machine, the console starts
`scripts\ovms-gpu.ps1` itself (OpenVINO Model Server with Phi-4-mini on the GPU, about 10 s to
load: the fine-tuned `phi4mini-menu` when `%USERPROFILE%\ovms-models\phi4mini-menu-int4-sym-g128`
exists, else the base model; `-Base` serves the base model), hidden, with its output kept in memory only, and stops it when the console ends: a Windows
job object stops it even if the console is killed. A server you started yourself is left running.
`--no-slm-start` turns this off. The server lists its model only once it is loaded, and Block 6b
counts it as up only then (before, an empty list counted as up and the first questions got 404).
See Block 6b below.

```text
dotnet run --project src/Assistant.Voice -- --slm
  ...
  Starting it (ovms-gpu.ps1: OpenVINO Model Server, on the GPU); waiting up to 3 minutes...
  Running after 8 s.
  test question "What is 2 + 3?" answered "5" in 564 ms; warm-up with a full screen's menu in 1444 ms
  Block 6b works.
```

Microphone audio never touches the disk: it stays in his in-memory buffers from Block 1 to Block
4. What to say, and what each line should do, is in
[demo/voice-demo.md](demo/voice-demo.md).

## Block 6b: SLM escalation

In command mode, when the grammar gives `kind: none`, Part 2 can ask a small on-device language
model what was meant. It is optional: with no model running, everything works grammar-only.

- **When.** Only all of: command mode; kind none; reason `no_match`, `not_said_alone` or
  `no_control_match` (never `not_valid_in_state`); speech confidence >= 0.6; not asleep; the
  model available; and a pre-filter: the words contain an action word (`slm.action_words`) or a
  word close to a control name on screen. "thanks for the update" never reaches the model.
- **Runtime.** `ILanguageAssist`: `OpenVinoAssist` (OpenVINO Model Server at
  `http://127.0.0.1:8000/v1`, the default runtime), `FoundryLocalAssist` (endpoint "auto" asks
  `foundry service status`), `NullAssist`. Chosen by `slm.runtime`; connects in the background,
  never blocks startup, re-checks every 60 s while down. `localhost` is rewritten to 127.0.0.1:
  .NET tries IPv6 first, which cost 2.1 s on every new connection to the IPv4-only server.
- **The model picks one number from a menu.** Part 2 lists everything the user could mean on
  this screen, numbered, from `commands.yaml`: each command valid in the list state, with one
  item per usable control for a `<control>` command (on the test Outlook screen: "2. switch to
  <app>", "7. scroll down", "11. click Send", "17. go to Sent Items"). The commands without a
  control come first, then the control items. Left out: `slm.menu_exclude` (sleep, stop, the mode
  switches), commands that act on a field when none has focus, password fields, and controls
  beyond the 50 nearest the focus. The menu item's name is the command's first pattern. The
  model answers with the number alone, capped at one token ("6"; "0" for not a command); Part 2
  keeps the menu, so the number is the whole command (action, control, args, target). An
  `<app>` item takes the app from the words when they name one app from `known_apps` or the
  installed apps ("please open google chrome for me" -> "google chrome"); only otherwise is a
  second short question asked for the app's name, and an answer that runs on past the name is
  cut back to the longest start of it that the words or an app name back up ("ObsidianNotes"
  for "go over to obsidian" -> "Obsidian"). The fine-tuned model on the iGPU wrote
  "ChromeChristine" and "TeamsTEAM" (2026-12-10), and the other-app guard then rejected those
  picks. An amount ("go down five") is read from the words heard. Confidence is the server's probability for that number token.
- **The commands alone first.** On a screen with controls, the model is first asked with only
  the commands without a control (10-25 items, the full menu's first items, same numbers). A pick
  there at `slm.min_answer_confidence` or more is used; anything else (0, unsure, a word) asks
  again with the full menu. A real screen's 50 controls make 110-130 items, and on those the
  model was rarely sure of a plain command. Measured on VS Code (162 controls read), no text field:

  | Said | Full menu (116 items) | Commands alone (10) |
  | --- | --- | --- |
  | "move down a little" | scroll down, p 0.71 | scroll down, p 0.99 |
  | "go down a bit" | scroll down, p 0.51 | scroll down, p 1.00 |
  | "make the window smaller" | 0 | minimise window, p 0.97 |
  | "close this window" | 0 | close window, p 0.96 |
  | "take me back" | the word "Go" | go back, p 0.75 |

  Talk stayed 0 on the short menu ("close the deal by friday", "i will send it tomorrow": 0 at
  p 0.93), and buttons ("press the bold button") got unsure picks there, so they go on to the
  full menu. One miss: "we need to scroll through the report later" got scroll down at 0.95;
  Block 9 asks before any 6b pick runs. The second question costs about 50-130 ms; the prewarmed
  full menu covers the short one, which is its beginning. On the suite: 115 of 128, as with one
  question (group L 21 of 29, M 13 of 16). With the commands first but one question it was
  112-113: the model sometimes answers the number on the line after the item it means.
- **How fast.** On a laptop (Phi-4-mini int4 on the Arc GPU, OVMS 2026.5): about 40-70 ms once
  the server has read the menu, 0.2-0.7 s for a screen it has not (15 to 50 controls), +0.12-0.17 s
  for an app name. So the menu is sent ahead (`Prewarm`): when a screen snapshot arrives and
  when speech starts (`speech.partial`; nothing is acted on), once per distinct menu, in command
  mode only. The live prompt keeps everything that depends on the screen first and the recent
  commands and words last, so what the server read is reused. Earlier versions: the model
  writing actions and control ids took 2-6 s and got 2 of 11 right; JSON picks took 1.2 s.
- **The code decides.** The number must be on the menu, an `<app>` item needs a name; then the
  same checks as before run on what the pick means (action in `commands.yaml`, control enabled
  with the pattern, args one of the command's own). Otherwise `kind: none`, reason
  `slm_invalid`. Probability below `min_answer_confidence` (0.6): a silent `slm_not_confident`
  ("click here" -> click Send at 0.33). Timeout (1.5 s for both questions) or no answer:
  `slm_unavailable`.
- **Results.** A command looks exactly like the grammar's. `0` is a silent kind none
  (`slm_not_a_command`). A one-number answer cannot express clarify or a plan; the code for
  several picks (clarify with a question built from the menu, a plan as kind none with
  `slm_plan_needs_v2` and `args.steps`) stays for an answer format that names more than one.
  Every 6b intent has `args.source: "slm"`, `slm_latency_ms`, `model`. See
  [CONTRACT-CHANGES.md](CONTRACT-CHANGES.md).
- **Known weakness (Phi-4-mini).** It is good at "which menu item is this?" and poor at "is
  this a command at all?": "send my love to everyone at home" and "click send on whatsapp" get
  click Send with probability 0.78 and 0.98. The guards: command mode only, the pre-filter,
  the **other-app guard** (words that name an app other than the focused one reject the pick:
  `kind: none`, reason `slm_other_app`, unless the pick opens or switches to that app; the
  app the window title ends with counts as the focused app too: "Untitled - Paint", whose
  process name was all Block 12 had, and "Calculator", hosted by "Application Frame Host"), and
  Block 9, which asks before running any 6b pick. `:bench` shows each pick under its row.
- **Not changed.** Examples A-E come out identical with the model on, and it is never asked.

### Block 6b on the NPU (experiment, 2026-12-08)

Can Block 6b's model run on the NPU instead of the GPU? Part 2's code path is the same either
way: it talks to whatever OpenVINO Model Server is on `127.0.0.1:8000`. **Result: it stays on
the GPU.** On the NPU every question takes about 1 s; on the GPU it takes about 50 ms.

The machine: Intel Core Ultra 7 258V, with the Intel AI Boost NPU (NPU4, driver 32.0.100.4240,
2025-08-29) and the Arc 140V GPU (driver 32.0.101.6326). The server is OVMS 2026.5.0 (OpenVINO
2026.5), and it sees CPU, GPU and NPU.

| Script | Serves |
| --- | --- |
| `scripts\ovms-gpu.ps1` | The default. Since 2026-12-10 the fine-tuned `phi4mini-menu` (tools/slm-dataset run 1, int4 symmetric, group 128) on the GPU with prefix caching; with `-Base`, or when that folder is missing, the earlier model `OpenVINO/Phi-4-mini-instruct-int4-ov` (AWQ int4, asymmetric, group 64) with its own `graph.pbtxt` |
| `scripts\ovms-npu.ps1` | `microsoft/Phi-4-mini-instruct` exported for the NPU (`optimum-cli export openvino --weight-format int4 --sym --ratio 1.0 --group-size 128`, into `%USERPROFILE%\ovms-models\npu`), with `--target_device NPU`, `--max_prompt_len 1536`, `--enable_prefix_caching true` and `--cache_dir`. `-Device GPU` serves the same model on the GPU |

**Prompt length.** The NPU compiles for a fixed prompt length. `Assistant.SlmProbe` reads real
screens the way `Assistant.Live` does and builds the 6b menu with Part 2's own `SlmPrompt`. It
then asks the server for `usage.prompt_tokens`, counting the system prompt, the chat template,
three recent commands and a long phrase. It prints counts only.

| Screen | Controls read | Menu items | Prompt tokens |
| --- | --- | --- | --- |
| Harness Outlook / Word | 3-4 | 18-31 | 291-355 |
| Notepad | 26 | 88 | 761 |
| Edge (blank page, settings) | 36-38 | 107-112 | 1023-1047 |
| Word (blank document) | 118 | 143 | 1133 |

`slm.max_controls` (50) bounds the menu, so Word's 1133 is close to the longest prompt any screen
gives. `--max_prompt_len 1536` leaves a quarter spare. A longer prompt is refused by the server,
and 6b then falls back to grammar only (`slm_unavailable`).

**NPU against GPU.** The new export ran on both devices, with only the device changed: the same
suite (128 cases) and bench (24), and the same screens.

| | NPU | GPU |
| --- | --- | --- |
| Load, cold (compiling) | 124.4 s | 16.3 s |
| Load, cached (`--cache_dir`) | 7.0 s | 4.0 s |
| 6b latency in the suite, with prewarm: p50 / p95 | 982 / 1106 ms | 51 / 87 ms |
| Same, without prewarm | 970 / 1294 ms | 44 / 127 ms |
| Bench, with / without prewarm: p50 / p95 | 953 / 1075, 960 / 1099 ms | 54 / 68, 46 / 154 ms |
| Real screens, first question: Notepad / Word / Edge | 975 / 2124 / 980 ms | 283 / 454 / 365 ms |
| Real screens, after prewarm | 917 / 1010 / 969 ms | 509 / 86 / 69 ms |
| Suite matched, with / without prewarm | 117 / 117 of 128 | 114 / 113 of 128 |
| Group L (SLM natural commands), with / without prewarm | 23 / 23 of 29 | 20 / 19 of 29 |
| Over 6b's 1.5 s budget (`slm_unavailable`) | L22 (both runs), L23 (without prewarm) | none |
| Failed to compile | nothing | nothing |

For reference, the GPU model in use (`scripts\ovms-gpu.ps1`) on the same suite matched 115 of 128
both ways. It got group L 21 and 20 of 29, at 46 / 56 ms with prewarm and 49 / 145 ms without.

What it found:

- **The NPU takes about 1 s per question, read or not.** Prewarm and prefix caching save
  nothing there: OVMS runs the NPU with its legacy (non-batching) pipeline. A pick that needs an
  app name asks two questions, so it does not fit 6b's 1.5 s (`slm.timeout_ms`). Neither does
  the first question on some screens.
- **The same weights pick differently on each device.** The NPU got more of group L right
  (23 against 20). Runs on one device also differ by a row or two between prewarm and no
  prewarm, where two menu items are nearly tied.
- **Decision: keep the GPU.** The rule was to make the NPU the default only if its p95 after
  prewarm came within 2x of the GPU's, with equal accuracy. It is 1106 ms against 87 ms, about
  13x. There is no `slm.device` setting: the device belongs to the server, so the default is
  which script runs, and that stays `scripts\ovms-gpu.ps1`. Nothing in Part 2 changes.

```powershell
dotnet run --project src/Assistant.SlmProbe
dotnet run --project src/Assistant.Harness    # then :suite --no-prewarm, :suite, :bench --no-prewarm, :bench
```

## Ported from the partner's Block 5

Four behaviours of the partner's Block 5 (his Layer 4: `Router`, `BuiltInPhrases`,
`ModeManager`), rebuilt in Part 2, since his Block 5 is not on the main path:

- **Chains.** In command mode, "open notepad and switch to word" gives two `mode.decision` +
  `intent` pairs, in order, same `utterance_id`. Only when every part between "and" / "then"
  (`chain.connectors`) is a whole command that would run, and at most `chain.max_commands` (4).
  Not chained: a part that acts on a control after one that opens, switches, closes or minimises
  a window (that control is on a screen Part 2 has not seen). Otherwise the utterance runs whole,
  as before (kind none, then 6b). Never while dictating. His version also splits at punctuation
  and finds the fewest commands covering run-on speech ("open chrome close edge"); not ported.
- **One-word short forms** (`command_mode_only` in commands.yaml): "back", "forward", "click",
  "click here", "click that", a bare number, "louder", "quieter". Commands only in command mode
  and only said on their own; while dictating they are typed ("Back."). "back" is `go_back`. The
  rest have no action in contract v1: kind none, reason `needs_v2_action`, `args.v2_action`
  (`go_forward`, `click_pointer`, `click_number` with `amount`, `volume_up`, `volume_down`), never
  sent to 6b. So "click here" in command mode no longer goes to 6b (suite M03 changed).
- **"default mode"** ("auto mode", "automatic mode"): `set_mode` with `mode: "default"`, which
  drops a spoken "command mode" / "dictation mode" so focus decides again.
- **Installed apps.** `UnderstandData.WithApps(names)` adds names the `<app>` slot accepts, kept
  apart from `known_apps` so block 6b's other-app guard is unchanged. `Assistant.Voice` fills it
  from Block 12's app index: his `StartMenuApps` scan and `AppNameIndex` spoken names, plus
  Windows' Apps folder (`shell:AppsFolder`, what Get-StartApps lists) for packaged apps with no
  shortcut file: Calculator, Paint, Clock, the new Outlook, Teams, the Store (2026-12-09: 70
  apps became 118 on the dev laptop). A shortcut file wins for the same name; the others start
  by `shell:AppsFolder\<AppID>`. The same
  names are Block 4's hotwords, and Block 10's open_app / switch_app start an app by its
  shortcut (`InstalledApps`). Harness and Live do not scan, so they keep `known_apps` only.

## Recovery commands: "type that", "make that a command", "scratch that"

For when the mode guessed wrong, or the words came out wrong. All three are in commands.yaml
(`args.recovery`) and off the 6b menu (`slm.menu_exclude`); Part 2's Block 6 handles them itself.

- **Block 11's hint.** A command-mode utterance that ends kind none with no SLM pick (no match, a
  failed check, no such control, or 6b found nothing) gets `say: heard.type_that {heard}` on its
  dropped `action.result`: "Heard 'thanks for the update'. Say 'type that' to type it." Not for
  a command v1 lacks (`needs_v2_action`) or a model pick below its threshold (silent by design).
- **"type that"** ("type it") types the last words heard, cleaned as Block 7 would for the
  focused field: one `type_text` with this utterance's id, `args.recovery: "type_that"` and
  `args.from_utterance_id`. The last words heard are the last utterance (or part) Part 2 routed
  that was not a recovery phrase or a setting ("command mode"); a leading "command" or escape
  word is left out. While dictating it types the last words again.
- **"make that a command"** ("make it a command", "that was a command") gives two pairs. First a
  `delete` with `args.scope: "last_dictation"` and `args.intent_id` naming the last `type_text`
  Part 2 sent (only while nothing but settings came after it). Block 10 presses Backspace once per
  character it logged for that intent, and only if that `type_text` finished, is still the last
  thing it did (settings, drops and not_supported in between are fine) and focus is still on the
  element it typed into; otherwise `failed nothing_to_delete` and nothing is removed. Then the
  same words routed as a command through Blocks 5 and 6, with 6b if they come out kind none.
- **"scratch that"** sends the same `delete` of the last dictation (`args.recovery:
  "scratch_that"`), and nothing after it. One level only: a second "scratch that" is kind none,
  reason `no_dictation`. "delete that" and "delete it" stay a plain `delete` (`not_supported` in
  Block 10), since in command mode they can mean the selected item.
- **Confidence.** "type that" and "make that a command" use the confidence of the recovery
  phrase, not of the earlier words: the user has seen the typed text or heard it read back, and
  says what it was.
- **Kept in memory only.** The last words heard live in `PipelineState` (`LastHeard`,
  `LastDictation`), never on disk.
- **Known limits.** Block 9 judges the delete and the command separately: if the delete is asked
  about (confidence between `AskAt` and `RunAt`) the command still runs at once, and the delete
  then finds something else acted and removes nothing. An app that changes typed text (Word's
  AutoCorrect turning "--" into a dash) makes the logged length wrong by that much.

## Interpretations beyond the brief

Agreed with the contract owner:

- **`confident` with stammer (example C).** If normalising dropped stammer fragments and word
  confidences exist, `confident` uses the mean confidence of the words that remain. Otherwise
  it uses speech confidence. Intent confidence is still speech confidence x match score.
- **Partial-name matches and clarify (example E).** Score = max(whole-name Levenshtein
  similarity, best same-length word run x `partial_name_factor` 0.72). Clarify when the top two
  candidates are within 0.10 and both are >= `clarify_floor` 0.70; otherwise accept >= 0.80;
  otherwise `kind: none`.

Decided while building (say if you want them changed):

- **`said_alone` for `<control>`.** A free slot would swallow trailing words ("click send when
  you are ready"), so the slot may be no longer than the longest control name on screen.
- **`valid_in_state` when nothing matched** is `true` (example B).
- **Timing.** Utterance end = `t_ms - latency_ms`, start = end - `audio_ms`.
  `t_start_ms`/`t_end_ms` span the matched words when word timings exist, else the whole
  utterance. This reproduces every example.
- **`t_ms` and `intent_id`** come from the shared clock and a counter. Tests replay each
  example's own readings through `ScriptedClock` and `Sequence`.
- **Clarify confidence** is speech confidence; there is no single match score.
- **args.** `matched_phrase` and `match_score` only for slot patterns (as in A, C, E, and not
  D). `kind: none` carries `matched_phrase`, `control_query`, `best_match`.
- **Mode state Part 2 owns.** Sleep (`pause_listening` / `wake up`), spelling
  (`start spelling` / `stop spelling`) and per-app clean/verbatim overrides are applied as soon
  as Part 2 emits them.
- **Lists.** `list_next` in a rich-text field has marker `""` (the editor continues the list
  on Enter); in plain text it types the next number.
- **Self-correction confidence** (0.93 in example B) is a per-marker value in `understand.yaml`.

Block 7 (dictation):

- **Verbatim style** (terminals, code editors, or "verbatim mode") types the words exactly:
  no cleanup and no added punctuation. Only the escape word is dropped.
- **Order matters.** Repeats are found after fillers are removed, so "we should uh we should"
  is a repeat (example B). The second occurrence is the one removed. Chained corrections
  ("Tuesday no Wednesday no Thursday") keep the last.
- **Proper noun** means a capitalised word that doesn't start a sentence; "I", "I'm" and the
  like don't count. **Numbers** are any word with a digit, plus the number words.
  **Negations** come from the list in `understand.yaml`.
- **Closed classes** are word lists plus shape patterns (`closed_class_patterns`: digits,
  clock times like `3:30pm`). Both words around the marker must be in the same class.
- **Held-out fillers** ("ummmm", "uhhh", "hmmmm") are fillers too: any letter of a filler may
  repeat, none may be dropped. Real words of that shape stay (`not_fillers`: "err").
- **A filler right after a number is a unit** and is kept: "cut it to 5 mm" keeps "mm"
  (part of `protected.numbers`). The cost: a real filler after a number ("3 um options") stays.
- **Weekdays and months get a capital** in clean style ("Meet Wednesday", "in January"),
  from the `closed_classes` named in `capitalize.classes`. "May" and "March" are also ordinary
  words, so they get one only next to a number ("May 5", "5 March"; "we may meet" stays).
- **Only fillers** ("um uh") give `kind: none`, `action: none`, since there's nothing to type.
- **removed[]** has one entry per deletion: fillers one word each, a repeat or correction as
  one span. `conf` appears only on self-corrections, as in example B.

Aligned with the partner architecture (Layer 4 and 5a), with no change to any message format:

- **Escapes.** `type <words>` and `literal <words>` are always typed (`escape_words`).
  `command <words>` is always a command (`force_command_words`): if it does not match, the
  intent is `kind: none`, never typed. A whole phrase such as "command mode" is not an escape.
- **Command and dictation mode.** With no focused field (`focused_field: null`) every
  utterance is a command. An utterance that is not a usable command gives `kind: none`, with
  args `heard`, `matched_phrase` (the closest phrase, or null) and `reason` (`no_match`,
  `not_valid_in_state`, `not_said_alone`, `not_confident`, `no_control_match`) for a "did you
  mean" hint, or for a later SLM step. Every command `kind: none` carries a reason. In a
  text field, today's rule applies. "command mode" and "dictation mode" (`set_mode`,
  `args.mode`) override focus until focus moves to another app or field.
- **Extra words around a command.** Leading fillers, `polite_words` at either end ("umm,
  click send", "please click send", "click send please") and a trailing "on / in [the]
  <focused app>" ("click send on outlook" while Outlook has focus) are skipped when that leaves
  a whole command phrase, so the command counts as said alone. Another app ("on whatsapp") is
  not skipped: it stays dictation, or kind none in command mode. `normalized_text` and `heard`
  keep every word. "close app" closes the focused window.
- **A click that fits nothing on screen, while dictating, is typed.** In a text field,
  "click here" or "click banana" passes all four checks, but no control fits (no accept, no
  clarify). Rather than drop the words, Part 2 types them: `mode.decision` says `dictation`
  with all four checks true. In command mode (or after "command") it stays `kind: none` with
  reason `no_control_match`, `control_query` and `best_match`. A clarify (example E) is unchanged.
- **set_mode args.mode** is `spelling`, `command`, `dictation` or `listening`.
  "wake up" and leaving spelling ("stop spelling", now also "done") send `listening`
  (stop spelling used to send `dictation`). Spelling also starts with "spell that".
- **Sound-alikes.** A control whose name sounds like what was said (`Text/PhoneticKey`, a
  small Metaphone-style key) scores `phonetic_score` 0.85, so "click sand" clicks Send and
  "click safe" finds Save. Only when no control contains the spoken words exactly, so
  example E ("sent": Send or Sent Items?) is unchanged.
- **Numbers.** Number words count as digits when matching control names ("page one" =
  "Page 1"). A `<number>` slot gives `args.amount`: "scroll down three" scrolls by 3.
- **Pause rule inside one utterance.** `IUnderstandPipeline.ProcessAll` (what
  `UnderstandService` calls) splits a dictated utterance at word-timing gaps of at least
  `pauses.command_pause_ms` (300). A stretch that passes all four checks on its own runs as a
  command; the rest is typed. So one `speech.final` can give several `mode.decision` /
  `intent` pairs, in order, with the same `utterance_id`. **Part 4 must expect that.**
  `removed[].word_index` still points into the whole utterance. A list command updates
  `list_state` for the stretches after it. `Process` keeps one result per utterance (the
  examples use it).

## Block 8: intent bus

The single place every intent meets before Block 9, whatever its source: Part 2 (Blocks 6, 6b
and 7) and the recovery commands today; keys, switches, gestures and the pointer (`intent.source`)
later. `IntentBus` in `Assistant.Contracts`: in process, in memory, no Windows APIs.

- **One door.** `Assistant.Voice`, `Assistant.Live` and `Assistant.Act.Try` hold the bus, never
  the executor: `Publish(intent)`, and `Confirm()` / `Reject()` for Block 9's question. Only the
  bus calls Block 9 (`IIntentRunner`, which `Executor` implements), so nothing gets past the
  safety gate, recovery commands and chains included.
- **Not a second queue.** A `System.Threading.Channels` channel with one reader, which hands each
  intent to Block 9 and does not wait for its action. Block 10's queue still runs one action at
  a time, and "stop" still skips that queue: it cancels the running action, the queued ones and
  any question. Yes and no go through the channel too, so they keep their place in line.
- **Order and identity.** Intents reach Block 9 in the order they were published. The bus owns
  the `intent_id` counter: Part 2 draws from it (`new Sequence(bus.NextId)`), an intent
  published with `intent_id` 0 gets the next id, and the counter moves past any higher id it
  sees. An id published already (within the last 4096) never reaches Block 9: its
  `action.result` is `dropped`, error `duplicate_intent_id`.
- **Observers.** `IntentPublished` (each intent as it goes to Block 9) and `ResultPublished`
  (every `action.result`: Block 10's and the bus's own). The consoles use it for the expired
  question today; it is the event his status bar would take. An observer that throws is skipped.
- **Messages unchanged.** The bus carries the contract's `intent` and `action.result` as they
  are; the one addition is the error code ([CONTRACT-CHANGES.md](CONTRACT-CHANGES.md)). Not in
  v1: priorities between sources, transport between processes, persistence. It logs nothing.
- **Known limit.** The voice and Live consoles still wait for each action's result before they
  take the next utterance (the next screen read should show what the last action did). So a
  spoken "stop" during a long `type_text` waits for it to finish, although Blocks 8 and 10
  would both let it through at once.

## Blocks 9 + 10: safety gate and action executor

Takes an `intent` and performs it on Windows. Every intent gets exactly one `action.result`
(new message, see [CONTRACT-CHANGES.md](CONTRACT-CHANGES.md)) for Block 11, which speaks it
through the screen reader. Windows only (`net10.0-windows`); no Part 2 project references it.

| Project | What |
| --- | --- |
| `src/Assistant.Act` | Block 9 `Safety/SafetyGate`; Block 10 `Execution/Executor`, `Resolve/` (target, pre-flight checks), `Handlers/`, `Platform/` (interfaces) and `Platform/Windows` (FlaUI UIA3 on one thread, CsWin32) |
| `src/Assistant.Act.Try` | Console: runs one action on the real desktop and prints its `action.result` |
| `src/Assistant.Live` | Console: typed speech through Part 2 and Blocks 9 + 10 on the real desktop (see [Testing block by block](#testing-block-by-block)) |
| `tests/Assistant.Act.Tests` | xUnit with a fake platform (no desktop needed); `contract/action-result-examples.json` validated against the schema |

- **Block 9 looks at the intent only.** At or above 0.85 a command runs. From 0.60 to 0.85 it
  asks first (`needs_confirm`, say `confirm.ask`): yes within 10 s runs it, no drops it
  (`confirm.rejected`), silence drops it without a word, and a new question replaces the old
  one. In the voice console a spoken yes must be heard at confidence 0.8 or more
  (`--yes-confidence`); a less clear one is not taken and the bar asks again, while a no counts at
  any confidence. A word said twice counts once ("yeah yeah", "no no"), and "wait" is a no.
  Each answer is in the utterance log (`answer`: yes, no or yes_unclear). Before 2026-12-10 any
  yes counted: "close window" in Claude closed it although the user meant no. Below 0.60, or `kind: none`, it is dropped. Dictation is not gated; clarify runs (it
  asks the question).
- **Risky commands always ask first** ("confirm send, delete, pay"), at any confidence from
  0.60 up: every block 6b pick (`args.source: "slm"`), `close_window`, and an invoke on a
  control whose name holds a word or phrase from `risk_words` in `data/understand.yaml` (send,
  delete, remove, discard, pay, buy, submit, sign out, ...; whole words, so "Sent Items" and
  "PayPal" do not count). `confirm.ask` carries `reason`: `confidence`, `slm`, `close_window`
  or `risky_control`. Below 0.60 they are still dropped. `SafetyOptions.RiskWords` is empty
  unless the caller passes the list; Assistant.Live and Assistant.Act.Try do.
- **One action at a time, in order.** `stop` jumps the queue and cancels the running action,
  the queue and any pending question. Timeouts: 3 s, 10 s for `open_app` (`timeout`,
  `app_not_responding`). The executor never throws; anything unexpected is `failed`,
  `exception`.
- **Pre-flight checks** before every OS action except `open_app` and `switch_app`:
  `focus_changed` (against the intent's snapshot while it is still the latest; after a "yes" to
  Block 9, against the screen the question was asked on, since the "yes" itself starts a new
  screen read; otherwise skipped and logged), `elevated_window`, `keys_held` (waits 300 ms),
  `terminal_enter`, and `not_enabled` for a control. A blocked action makes no OS call.
- **Actions.** toggle, invoke, expand, collapse, focus, scroll, open_app (Notepad, Word, Edge,
  File Explorer, Settings; an open window is switched to), switch_app, minimize_window,
  close_window, copy, paste, undo, go_back, select all, new_line, new_paragraph, type_text, delete
  of the last dictation ("make that a command", "scratch that": Backspace x the logged length),
  and the internal ones (pause_listening, set_mode, captions_toggle, show_changes, ask_user).
  `not_supported`: list_start, list_next, list_end, indent, outdent, restore, any other delete,
  and select without scope `all`.
- **Log.** `demo/output/act-log.jsonl`, one line per result with the executor's notes. No
  words: typed text only as its length, and the say args that carry words (`text`, `heard`) are
  left out of the line. The last 20 results with an `undo` are kept.

Try it: bring the window to the front during the `--delay` (default 3 s). The intent has
`snapshot_id` -1 (there is no screen model here), so `focus_changed` is skipped and the target
is found by name. `--conf` below 0.85 gives `needs_confirm`; `--confirm` says yes. `--help`
lists the options.

```powershell
dotnet run --project src/Assistant.Act.Try -- toggle Bold --state on --conf 0.95 --delay 3
dotnet run --project src/Assistant.Act.Try -- open_app notepad
dotnet run --project src/Assistant.Act.Try -- type_text "hello world" --delay 3
```

Decided while building (say if you want them changed):

- **`error`** is a string or null; one code beyond the brief, `exception`.
- **toggle without `args.state` flips**: commands.yaml gives check/uncheck no state.
- **`sensitive`** is also true when the live focused element is a password field, even if the
  snapshot says otherwise.
- **Undo for minimize** is `switch_app {app}` (restore is not supported).
- **invoke is verified** when the foreground window, the number of windows or the focus
  changes within 500 ms; otherwise it is `done` with `verified: false`.
- **Typing is paced.** Each character goes as a Unicode key event, 25 ms apart. Windows 11
  Notepad reads injected keys late: sent in a burst, later characters all came out as the last
  one sent, and a capital could lose its Shift ("thursday"). At 20 ms it was right every time.
  100 characters take about 3 s, so type_text's timeout grows by 40 ms a character, and `stop`
  ends typing part-way. Shortcut keys pause 25 ms between keys for the same reason.
- **open_app word** starts Word with `/w`: a blank document, not the Start screen, which has
  no text to type into and no Bold to toggle. If Word is already open, it switches to Word's
  window as it is, Start screen included.
- **new_line** is Shift+Enter in rich text and Enter elsewhere. The try-it tool has no
  snapshot, so it always sends Enter.
- **close_window** waits 1.5 s. A save prompt that is a new window, or a window inside the
  app's window, gives `close.dialog_shown`. Windows 11 Notepad draws its prompt inside the page,
  so it may report `close.still_open` instead.
- **The try-it result** has `snapshot_id` -1, below the schema's minimum of 1. Real intents
  always carry a snapshot id.

## Field test: Blocks 4-7 from audio

`Assistant.Field` speaks every case of `data/suite.yaml` with each English Windows voice
installed here (SAPI, through COM). It decodes each clip with his Block 4: Parakeet, with the
hotwords `Assistant.Voice` would give it for that mode and screen, and with the recheck below.
Part 2 then runs on the case's screen (the harness's Outlook or Word), and the result is scored
as the typed suite is. Each miss says why:

| Cause | Meaning |
| --- | --- |
| `misheard` | Block 4 wrote other words ("Click Cent.") |
| `not_confident` | Heard right, but under `thresholds.confident` |
| `spoken_only` | Heard right and confident; the case matches typed but not spoken (timings, pauses) |
| `also_typed` | Part 2 misses the case typed too: not a speech problem |

```powershell
dotnet run --project src/Assistant.Field
dotnet run --project src/Assistant.Field -- --only A,F --tokens
dotnet run --project src/Assistant.Field -- --confident 0.85
```

Options: `--voices`, `--rate`, `--only`, `--slm`, `--csv` (default
`demo/output/field-results.csv`), `--clips`, `--fresh`, `--models`, `--list`, `--tokens`,
`--no-hotwords`, `--no-recheck` and `--confident` (tries another value without editing
`data/understand.yaml`). The 11 cases that set their own confidence are left to the typed suite.
The clips are synthetic speech kept in `%TEMP%\assistant-field`; no microphone audio is
written.

Results on 2026-12-08, from 117 spoken cases (voices David and Zira, grammar only). The same
cases typed match 87.

| `thresholds.confident` | David | Zira | Block 9 asks first |
| --- | --- | --- | --- |
| 0.85 (until 2026-12-08) | 72 | 71 | 0 |
| 0.75 | 82 | 82 | 9 |
| 0.60 (in use since 2026-12-08) | 85 | 84 | 11-12 |

What it found:

- **Short commands heard right come back under 0.85.** A word's confidence is the geometric
  mean of its tokens' probabilities, and an utterance takes its lowest word. Casing and other
  spellings of the same word split that probability: in "Switch to Word." the token "▁W" gets
  0.35, because "word" took the rest. So "click send" scores 0.76-0.79, "command mode"
  0.78-0.80 and "exit list" 0.82, all heard right. At 0.85, Part 2 typed or dropped such a
  command before Block 9 saw it. Lowering the threshold breaks no case that passes at 0.85, so on
  2026-12-08 the user lowered `thresholds.confident` to 0.60. A command heard at 0.60 to 0.85 now
  reaches Block 9, which asks "yes or no" first; only at 0.85 and above does it run at once.
- **Hotwords can push a word heard right to near zero.** Biased towards "start bullet list",
  Parakeet spells "list" as "▁li" 0.00 "st" 0.04, instead of "▁l" "ist" 1.00. Block 4's recheck
  (`HotwordRecheck` in `Assistant.Speech.VoicePc`, wrapping his recogniser) handles this. When a
  boosted decode of up to six words comes back under 0.85 (what Block 9 runs without asking), the same audio is
  decoded again without hotwords:
  - if the words are the same (ignoring case and punctuation), each word keeps its better
    confidence;
  - if not, the boosted result stands.

  It never changes a word. "close app" goes from 0.04 to 0.67, and "start bullet list" from 0.01
  to 0.83. Only those utterances pay for a second decode. It is also asked of the partner
  ([docs/requests-for-voicepc.md](docs/requests-for-voicepc.md), item 11).
- **Numbers heard as words.** "scroll up 2" comes back as "Scroll up too." A number slot right
  after a command's own words now takes "to"/"too" (2), "for" (4), "won" (1) and "ate" (8).
  Never alone, and dictated text is never rewritten.
- **Still lost:** homophones of control names, such as "click sent" heard as "Click Cent." and
  "sent items" as "scent items".

Real voice scores lower than these synthetic voices. Known phrases said on their own got 0.06 to
0.48 in the first `Assistant.Voice` run (`demo/output/voice-log.jsonl` holds the confidences;
no words): still under 0.60.

## Testing block by block

Every block has unit tests that need no desktop, and a way to try it by hand. The harness and
`Assistant.Live` take a typed line in place of speech: `text | confidence | activation | profile`.

| Block | Unit tests (`--filter` on these classes) | By hand |
| --- | --- | --- |
| 4 hotword recheck | `HotwordRecheckTests` | `Assistant.Field -- --tokens` (and `--no-recheck`) |
| 5 mode router | `ModeRouterTests`, `ListeningModeTests`, `NormalizerTests`, `PauseSplitTests` | harness: the `mode.decision` line; `:field off` for command mode |
| 6 command engine | `CommandEngineTests`, `CommandExtrasTests`, `CommandCatalogTests`, `ControlMatcherTests` | harness with `demo/block6-demo.txt` |
| 6b SLM escalation | `SlmEscalationTests`, `BenchIntegrationTests` | harness `:slm status`, `:bench` |
| 7 dictation | `DictationEngineTests`, `DictationPropertyTests`, `TextHelperTests` | harness with `demo/block7-demo.txt` |
| Part 2 as a whole | `ExampleTests` (examples A-F), `ContractTests` | harness, `:suite` |
| 8 intent bus | `IntentBusTests` (both projects), `Block8BoundaryTests` | every console below goes through it |
| 9 safety gate | `SafetyGateTests` | `Assistant.Act.Try ... --conf 0.7` asks first; add `--confirm` to say yes |
| 10 executor | `ExecutorTests`, `HandlerTests`, `ResolveTests`, `ActionResultContractTests` | `Assistant.Act.Try` |
| 11 bar | `BarFeedTests`, `Block11BarTests` (through his `FeedbackModel`), `AcceptSettingTests` | `Assistant.Voice`: the bar at the top of the screen |
| Part 3 stand-in | `ScreenReadingTests` | `Assistant.Live`, `:screen` |
| 4 to 7 from audio | `FieldTests`, `NumberSoundsLikeTests` | `Assistant.Field`: the suite spoken |
| 5 to 10 together | | `Assistant.Live` |

```powershell
dotnet test tests/Assistant.Understand.Tests --filter "FullyQualifiedName~ModeRouterTests"
dotnet test tests/Assistant.Act.Tests --filter "FullyQualifiedName~SafetyGateTests|FullyQualifiedName~HandlerTests"
```

The Understand tests reference the harness, so close a running harness first: its files are
locked while it runs and the build cannot copy over them.

### Part 2 into Blocks 9 + 10, live

`Assistant.Live` starts where Block 5 starts and ends where Block 10 ends. For each typed
line it reads the window in front with UI Automation, runs Part 2 on that snapshot, then
Blocks 8, 9 and 10, and prints the `mode.decision`, `intent` and `action.result` and what
Block 11 would say. The screen reading stands in for Part 3: the app, the focused text field
and up to 300 usable controls nearest the focus, with `list_state` always none and no events.
A big window such as a browser can take a second or more to read.

```powershell
dotnet run --project src/Assistant.Live -- --app notepad
Get-Content demo/live-notepad.txt | dotnet run --project src/Assistant.Live -- --app notepad
Get-Content demo/live-word.txt | dotnet run --project src/Assistant.Live -- --app word
```

`--app` brings that app to the front before each line and the console back after. Without it,
switch to the window yourself within `--delay` seconds (default 3). `--no-act` stops after
Part 2. An action on the window in front is not run while the console itself is in front.
Meta commands: `:screen` (what Part 2 sees), `:app word`, `:app off`, `:delay 5`, `:act off`,
`:help`, `:quit`.

What it did on Notepad and Word:

| Typed | Part 2 | Blocks 9 + 10 |
| --- | --- | --- |
| `open notepad` | command `open_app` | Notepad opens (`app.opened`) |
| `select all` | command `select`, scope all | Ctrl+A |
| `um so the meeting is moved to thursday` | dictation | types "So the meeting is moved to Thursday." |
| `new line` | command `new_line` | Enter |
| `toggle bold` (in Word) | command `toggle`, target Bold, 0.95 | Bold on, verified (`toggle.on`) |
| `toggle bolt \| 0.9` (in Word) | command `toggle` Bold, 0.765 (sounds like Bold) | `needs_confirm`: `yes` toggles it, `no` drops it (`confirm.rejected`) |

Block 9 asks when the command's confidence is between 0.60 and 0.85: speech heard at that level
(`toggle bold | 0.7`), or a match less than exact (`toggle bolt | 0.9`). In a text field, a
command phrase heard below 0.60 fails Block 5's `confident` check and is typed:
`toggle bold | 0.5` types "Toggle bold.". In command mode it becomes kind none.
