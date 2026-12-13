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
repo, [Voice-Controlled-PC](https://github.com/AbhinavM1shra/Voice-Controlled-PC): his library
is in `external/voice-controlled-pc` as ordinary files, copied from his 4a4537b on 2026-12-11
(it was a git submodule before; his main is now this repo). Only he changes it. His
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
| `--log <file>` or `--log none` | Set the utterance log; the default is `demo/output/voice-log.jsonl`. It holds ids, routes, confidences, timings and lengths, and no words. Since 10 Dec every line (here and in `act-log.jsonl`) starts with `time` (local, ISO 8601 with the offset) and `session` (one id per run), and `refused` lists actions not run because this console was in front. |
| `--log-words` | Add the words heard to that log. Development only. |
| `--yes-confidence <0-1>` | Block 9: a spoken yes to a question counts only at this speech confidence or more (default 0.8). A no counts at any confidence. |
| `--apps [name]` | Block 12: list the installed apps it knows, or what one name starts, then exit. |
| `--json` | Also print the contract messages (`speech.final`, `mode.decision`, `intent`, `action.result`) under each block's line. |
| `--pretty` | `--json`, indented. |
| `--no-bar` | No status bar. By default his bar (Block 11) sits at the top of the screen, as Voice Access does: what was heard, what runs and how it went, Block 9's questions, the mode, and stop, mode and microphone buttons. Never with `--wav`. |
| `--classic-bar` | Draw that bar as the classic strip. Since 11 Dec the default is the Voice Island, a capsule at the top centre that grows for each state; a question there has Yes and No buttons (the same as saying them) and a bar that runs down over its 10 s answer window. `--island` is still accepted and does nothing. |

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
`scripts\ovms-gpu.ps1` itself with its defaults (OpenVINO Model Server with Qwen3-4B on the GPU
for the planner, about 10 s to load; `-Model Phi4Menu` by hand serves the fine-tuned
`phi4mini-menu` from `%USERPROFILE%\ovms-models\phi4mini-menu-int4-sym-g128` for the menu,
falling back to `-Model Phi4` when that folder is missing), hidden, with its output kept in memory only, and stops it when the console ends: a Windows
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

### Block 6b as a planner with a step queue (2026-12-10, the default)

**Update, 10 Dec (after the 14:12 field run).** Lost commands were mostly stopped before the
model, so: grammar matches that were only unsure (`not_confident`) now go to the planner;
5 words or more pass the word filter (`slm.prefilter_min_words`); volume, brightness, Caps Lock
and media keys exist, with a repeat count (`times`); "tab" is turned into Ctrl+T, Ctrl+W or
Ctrl+Tab and never closes a window; the prompt lists the open apps. To keep the prompt small,
titles and field names are clipped to 80 characters, control names to 40, and the controls line
stops near `slm.max_control_list_chars` (1500). The console prints each prompt's size in tokens;
with `--log-words` the live part of each prompt is saved to `demo/output/slm-prompts.txt`.

`slm.mode: planner`. Field runs showed one function per grammar action, with control ids from
the window the words were heard on, could not handle natural requests that span windows. The
planner gives the model a handful of typed step tools instead (`open_app`, `window`, `click` and
`focus_field` by control **name**, `type_text`, `press_keys`, `scroll`, `select_all`, `format`,
`ask_user`) and asks for the whole request at once, up to `max_plan_steps` (8).

- **One question.** The first step carries the plan in words (`args.plan_readback`), and the bar
  asks "Open notepad, type “hello”, then press Ctrl+S? Say yes or no." Later steps run under that
  yes; a risky step (close, Alt+F4, a risky button) still asks on its own.
- **A queue.** Steps run one at a time. When a step has run, the screen is read again and the
  next step is bound to it: a control name is matched in the window now in front.
- **Repair once.** A step that fails, or names a control the new window does not have, gets one
  more request with the screen as it is now, what has run and what went wrong. If that fails
  too, the plan stops and the bar says "Stopped at step N of M: ...". "Stop" drops the rest.
- **Guards.** Text to type must be words the person said (and not the whole utterance), a window
  step needs a word that asks for it, a focus on the field that already has focus and an
  `open_app` of the app in front are left out. Every step is still checked by Blocks 9 and 10.
- **Grammar chains** use the same idea: in "switch to notepad and close it", close is read again
  on the window in front after the switch (the third field run asked to close Chrome).
- **Bench.** `SlmPlannerLiveBench` runs 32 natural requests against the model in understand.yaml
  and writes `demo/output/planner-bench.md`. 10 Dec, Qwen3-4B int4 on the Arc GPU: 31 of 32
  right, median 1.2 s, slowest 3.6 s.
- **Reliability.** One request at a time to the server (a prewarm is skipped while one runs),
  `cold_tool_timeout_ms` (15 s) until the server has answered once, a re-check every
  `availability_retry_s` (10 s) while it is down, and the bar says when it stops or comes back.

### Block 6b with tool calls: Qwen3-4B (issue 7, decision 5, 2026-12-09)

`slm.mode: tool_calls` (the default until 10 Dec) asks a tool-calling model instead of the menu; the
menu above is unchanged and is the fallback. **Not yet run against a real server**: everything
below is checked with fakes only, and the model has to be downloaded first (see the commands
at the end). Not measured yet: speed, accuracy on the suite, prompt length on real screens.

- **Model and server.** `OpenVINO/Qwen3-4B-int4-ov` (Apache-2.0; INT4 symmetric, group 128,
  AWQ; about 2.3 GB; needs OpenVINO / OVMS 2026.0 or newer) on OVMS, with
  `--tool_parser hermes3` (OVMS's docs list it for Qwen3; there is no `qwen3` tool parser) and
  `--reasoning_parser qwen3`. Part 2 sends `chat_template_kwargs: {enable_thinking: false}`,
  `tool_choice: auto`, temperature 0, at most 320 tokens, no logprobs, to the model found in
  `/models` for `slm.tool_model` (`qwen3-4b`).
- **The functions.** One per contract action that 6b may use, built from `commands.yaml`
  (`SlmTools`, the same catalogue as the menu and the validator): name = the action's wire name
  (`invoke`, `scroll`, `switch_app`, ...); parameters = what that action can carry: `control` as
  an enum of the usable control ids on this screen (so the model cannot invent one), the fixed
  args of its commands as enums (`direction: up | down | ...`), `amount` (1-999) where the
  command takes a number, `app` where it names one; `additionalProperties: false`. Left out as
  for the menu: `slm.menu_exclude`, actions not valid in the list state, field actions with no
  field, control actions with no usable control. The prompt lists the controls as
  `c1: Send (Button)`; its screen part comes first, so prewarm works as with the menu.
- **Reading the answer.** OpenAI `tool_calls` (arguments as a JSON string or object). If the
  server's parser leaves the calls in the text: Hermes `<tool_call>{...}</tool_call>` blocks, or
  a JSON object or array of `{name, arguments}` (a `<think>` block and code fences are dropped).
  Broken JSON is rejected (`slm_invalid`), not ignored. No call: not a command
  (`slm_not_a_command`).
- **The code decides.** Every call: the action is in `commands.yaml`, the function was offered,
  the arguments match its JSON schema (required keys, no others, type, enum, range, no empty
  strings), then the same checks as the menu's (control on screen, enabled, with the pattern;
  args one of the command's own; nothing on a control after a step that changes the window; the
  other-app guard). Any bad call rejects the whole answer.
- **Plans.** Several calls are a plan: one intent per step, in order, all with the utterance's
  `utterance_id`; the first keeps the grammar's `intent_id`, the others take new ones; each has
  `args.plan_id` (the first step's `intent_id`), `plan_step` (1-based) and `plan_steps`. At most
  `slm.max_plan_steps` (5); more rejects the whole answer. The executor's same-utterance rule
  (an earlier `switch_app` / `open_app` step sets the app the next steps expect) applies as for
  the grammar's chains.
- **Confidence and Block 9.** Tool calls carry no token probabilities, so a call's confidence is
  speech x 0.75 (`UnknownAnswerConfidence`, as for a menu pick without logprobs). Block 9 asks
  before any 6b intent anyway; for a plan it asks **once**, on step 1 (`confirm.ask` with
  `plan_steps`; the bar says "Scroll, then 1 more step? Say yes or no."). The later steps wait
  for that answer (`needs_confirm`, `confirm.plan_step`) instead of replacing the question. After
  the yes, each later step goes through every other risk rule on its own (`JudgeApprovedStep`:
  close_window, a risky control, risky keys, the drop threshold) and asks again if one applies,
  with the steps after it waiting behind that question. A no, no answer, a newer question or
  stop drops every waiting step (`plan.step_skipped`, or cancelled for stop).
- **Falling back to the menu.** `slm.mode: menu`; or the server has no model for
  `slm.tool_model` (Phi-4-mini only, as today: `:slm status` says "qwen3-4b is not served: the
  menu is used"); or it refuses a request with tools (400 / 422), for that utterance. With only
  Qwen3 served, the menu asks Qwen3 too. A tool answer slower than `slm.tool_timeout_ms` (4000,
  a guess until measured) is `slm_unavailable`, with no second try on the menu.
- **Probe.** `dotnet run --project src/Assistant.SlmProbe -- --mode tool_calls` counts the
  tool-call prompt (functions included) on the harness screens and Notepad, Word and Edge;
  `--say "hop over to word and go down a bit"` also asks the model on each screen and prints the
  calls (actions and argument keys only), where they came from (tool_calls or text) and the time.

**Setting it up (not done on this laptop; nothing was downloaded or started).** OVMS 2026.0 or
newer at `%USERPROFILE%\ovms\ovms.exe`. Download once, about 2.3 GB from Hugging Face; this also
writes the model's `graph.pbtxt` with the tool parser:

```powershell
& "$env:USERPROFILE\ovms\ovms.exe" --pull --source_model OpenVINO/Qwen3-4B-int4-ov --model_repository_path "$env:USERPROFILE\ovms-models" --task text_generation --target_device GPU --tool_parser hermes3 --reasoning_parser qwen3 --enable_prefix_caching true
```

Then serve it (the script refuses to start, and prints the command above, if the model or its
tool parser is missing):

```powershell
.\scripts\ovms-gpu.ps1
```

Then check it from the harness (`:slm status` should say "mode tool_calls with
OpenVINO/Qwen3-4B-int4-ov") and run the probe and `:bench`. `.\scripts\ovms-gpu.ps1 -Model Phi4`
serves the old menu model. For the NPU, `scripts\ovms-npu.ps1` (default `-Model Qwen3`) needs a
channel-wise export (`optimum-cli export openvino -m Qwen/Qwen3-4B --weight-format int4 --sym
--ratio 1.0 --group-size -1`, which downloads about 8 GB of original weights) and a
`-MaxPromptLen` measured with the probe; the GPU stays the default.

**Ollama instead of OVMS (10 Dec 2026, `slm.runtime: ollama`).** OVMS on the GPU stays the
default in data/understand.yaml. To use Ollama, change `runtime: openvino` to `runtime: ollama`
there, or for one run set `$env:ASSISTANT_SLM_RUNTIME = "ollama"` in the terminal first; the
model is then `slm.ollama_tool_model` (`qwen3.5:4b`). Part 2 talks to Ollama's OpenAI API at `slm.ollama_endpoint`
(`http://127.0.0.1:11434/v1`). `slm.ollama_tool_model` is Ollama's tag as `ollama list` shows it
(`qwen3.5:4b`). Thinking is turned off with `reasoning_effort: "none"` on every request:
Ollama ignores OVMS's `chat_template_kwargs`, and with thinking on a menu pick comes back empty
and a tool call takes 10.5 s instead of 4.3 s. Token probabilities work.

```powershell
ollama pull qwen3.5:4b
ollama serve
```

Check it with `:slm status` in the harness ("Ollama, model qwen3.5:4b, available, ... mode
tool_calls with qwen3.5:4b"). **On this laptop Ollama runs on the CPU only (`ollama ps`: 100%
CPU)**, so every tool call takes 12-14 s with Part 2's real prompts (1,700-3,600 tokens, per
`Assistant.SlmProbe`), and every one times out at `slm.tool_timeout_ms` (4 s): `:bench` gives
`slm_unavailable` for all 12 escalated rows. The calls themselves are right (switch_app and
scroll for "hop over to word and go down a bit"). Ollama's default context is 4,096 tokens and
the longest prompt is 3,648. For live use, serve Qwen3-4B on the GPU with OVMS (above;
`runtime: openvino`, `tool_model: qwen3-4b`), or try Ollama's Vulkan backend for the Arc GPU
(`$env:OLLAMA_VULKAN = "1"; ollama serve`, then check `ollama ps`).

**Practice-run fixes (10 Dec 2026).** From the first practice run's logs:
- "What can I say" opens the bar's help panel. Other commands that contract v1 lacks ("louder")
  say "Not supported yet: volume up." on the bar and in the console, instead of nothing.
- The console guard finds its own window at start-up, before the models load, from the process
  tree: a classic console's window, or the terminal that hosts it (in VS Code, every VS Code
  window). The start-up line "Never acted on: ..." names it. A refused action is printed and
  logged (`refused` in the voice log).
- A command dropped below the ask band shows "Didn't catch that. Say it again." with the error
  earcon.
- One or two words heard below 0.30 are dropped as noise, not typed
  (`thresholds.noise_dictation_below` / `noise_dictation_max_words`; 0 words turns it off).
  Dropped rather than asked about: a question for every cough is worse than repeating a word.
- An exact app name ("open notepad") runs from 0.60 instead of asking up to 0.85. A sound-alike
  ("open nodepad"), 6b's pick and close_window still ask (`SafetyOptions.RunExactAppNames`).
- `app_aliases` in understand.yaml: "vs code" and "code" open Visual Studio Code.
- Tests never write to `demo/output`; both logs carry `time` and `session` on every line.

### Qwen on the GPU without Ollama (10 Dec 2026)

OVMS 2026.5.1 (`ovms_windows.zip` from the model_server GitHub release, unzipped to
`%USERPROFILE%\ovms`) serves the model on the Arc 140V directly; Ollama is not needed. Measured
on this laptop (Core Ultra 7 258V, 32 GB), same bench (24) and suite (126):

| | Qwen3-4B int4 (OVMS, GPU) | Qwen3.5-4B int4, own conversion (OVMS, GPU) | qwen3.5:4b (Ollama, CPU) |
| --- | --- | --- | --- |
| Server start | 15 s | 7-19 s | |
| Bench 6b latency p50 / p95 | 0.66 / 1.8-2.4 s | 1.6 / 2.4 s | every call over 4 s |
| Suite 6b latency p50 / p95 | 0.72 / 1.5 s | 1.6 / 2.5 s | |
| Real screens, "hop over to word and go down a bit" | 0.9-1.6 s, `focus` (wrong) | 2.4-3.2 s, switch_app + scroll (right) | 12-14 s, right |
| Bench / suite matched | 21 of 24 / 117 of 126 | 21 of 24 / 114 of 126 | 0 of 12 escalated |
| Memory (ovms private / GPU shared) | 3.0 / 2.6 GB | 4.4 / 3.8 GB | |

Qwen3-4B stays the default: about 2.5 times faster and three more suite cases right. Qwen3.5-4B
plans multi-app phrases better but picks more commands out of ordinary sentences ("close the
deal by friday" -> close_window, "open your heart" -> open Outlook; Block 9 asks first for every
6b pick) and fails on "show me my sent items" (`slm_invalid`). Both fit under
`slm.tool_timeout_ms` (4 s; the slowest call was 3.2 s). Running OpenVINO GenAI in the app
instead of OVMS would save about 4 ms of local HTTP a call (55 ms for a one-token answer, 0.6-2.5 s
for a tool call), and Intel has no official .NET binding, so the server stays.

**Qwen3.5-4B on the GPU.** OpenVINO publishes no int4 build, so it was converted here: Python 3.12
in its own folder (uv), optimum-intel 2.4, openvino 2026.5.1, nncf 3.5, transformers 5.15, CPU
torch. Optimum exports it only as image-text-to-text, so OVMS runs its VLM pipeline. Its tool
calls are Qwen3-Coder XML: the graph needs `--tool_parser qwen3coder` (hermes3 returns none).

```powershell
optimum-cli export openvino --model Qwen/Qwen3.5-4B --task image-text-to-text --weight-format int4 --sym --group-size 128 --ratio 1.0 --trust-remote-code "$env:USERPROFILE\ovms-models\Qwen3.5-4B-int4-ov"
& "$env:USERPROFILE\ovms\ovms.exe" --configure --model_path "$env:USERPROFILE\ovms-models\Qwen3.5-4B-int4-ov" --task text_generation --target_device GPU --tool_parser qwen3coder --reasoning_parser qwen3 --enable_prefix_caching true
.\scripts\ovms-gpu.ps1 -Model Qwen35
```

Then set `slm.tool_model: qwen3.5-4b` in data/understand.yaml (back to `qwen3-4b` for Qwen3-4B).

### Block 6b on the NPU (experiment, 2026-12-08)

Can Block 6b's model run on the NPU instead of the GPU? Part 2's code path is the same either
way: it talks to whatever OpenVINO Model Server is on `127.0.0.1:8000`. **Result: it stays on
the GPU.** On the NPU every question takes about 1 s; on the GPU it takes about 50 ms.

The machine: Intel Core Ultra 7 258V, with the Intel AI Boost NPU (NPU4, driver 32.0.100.4240,
2025-08-29) and the Arc 140V GPU (driver 32.0.101.6326). The server is OVMS 2026.5.0 (OpenVINO
2026.5), and it sees CPU, GPU and NPU.

**Memory on the target laptop (issue 7; corrected 10 Dec).** The target is this laptop: Core Ultra 7
258V, Arc 140V GPU, 32 GB (24 GB was a wrong number), so the 258V results here are from the
target. The Arc 140V shares system memory, so as a sanity check of the budget for Qwen3-4B INT4
(about 2.3 GB on disk) plus Parakeet and Silero in the voice app, start
`scripts\ovms-gpu.ps1` and `Assistant.Voice`, say a few commands so the model has answered once,
then run this in PowerShell:

```powershell
Get-Process ovms, Assistant.Voice, Assistant.Field -ErrorAction SilentlyContinue | Select-Object Name, Id, @{n='WorkingSetMB';e={[math]::Round($_.WorkingSet64/1MB)}}, @{n='PrivateMB';e={[math]::Round($_.PrivateMemorySize64/1MB)}}; (Get-Counter '\GPU Process Memory(*)\Shared Usage').CounterSamples | Sort-Object CookedValue -Descending | Select-Object -First 5 InstanceName, @{n='GpuSharedMB';e={[math]::Round($_.CookedValue/1MB)}}; Get-CimInstance Win32_OperatingSystem | Select-Object @{n='FreeGB';e={[math]::Round($_.FreePhysicalMemory/1MB,1)}}, @{n='TotalGB';e={[math]::Round($_.TotalVisibleMemorySize/1MB,1)}}
```

The GPU instance names carry the process id (`pid_1234_...`): match them to `ovms`. Record
the working set, private memory, GPU shared memory and free memory.

| Script | Serves |
| --- | --- |
| `scripts\ovms-gpu.ps1` | The default. `-Model Phi4`: `OpenVINO/Phi-4-mini-instruct-int4-ov` (AWQ int4, asymmetric, group 64), with its own `graph.pbtxt`. `-Model Phi4Menu` (2026-12-10): the fine-tuned `phi4mini-menu` (tools/slm-dataset run 1, int4 symmetric, group 128) on the GPU with prefix caching, or `-Model Phi4` when its folder is missing. With no `-Model`, Qwen3-4B for the planner (see the script) |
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

## One command grammar: data/commands.yaml (issue 7, 9 Dec)

`data/commands.yaml` is the only command grammar. The partner's `BuiltInPhrases` is gone from
his main branch; his router, hotwords, bar titles and "what can I say" panel load this file
(`CommandsYaml`, in `external/voice-controlled-pc`). His apps take `--commands <file>`, then
`$VOICEPC_COMMANDS`, then look for `data/commands.yaml` upwards from the app and the current
folder, so inside this checkout they find this file. From his phrases, the ones that map to a v1
action were added here as synonyms ("switch to dictation mode", "mic off", "next line",
"numbered list", "next bullet", "hit <keys>", "tap <number>" and others), plus `what_can_i_say`
(`none`, `v2_action: show_help`). The rest have no v1 action, or belonged to features that were
never built or are shelved, and were dropped: snap, show desktop, search, volume set, settings,
named-app close/minimise, word correction, spelling.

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
  and only said on their own; while dictating they are typed ("Back."). "back" is `go_back`; a
  bare number is `click_number` since 2026-12-09 (suite P09 changed). The rest have no action in
  contract v1: kind none, reason `needs_v2_action`, `args.v2_action` (`go_forward`,
  `click_pointer`, `volume_up`, `volume_down`), never sent to 6b. So "click here" in command mode
  no longer goes to 6b (suite M03 changed).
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
  reason `no_dictation`. Block 10 drops it with `failed.no_dictation` and the bar says "Nothing to
  scratch" (it used to be silent; review issue 6). "delete that" and "delete it" stay a plain `delete` (`not_supported` in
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

## Formatting commands, lists and spoken punctuation

Added 2026-12-09 (review issue 4). Block 10's keys are under
[Blocks 9 + 10](#blocks-9--10-safety-gate-and-action-executor); the new `format` action and
list args are in [CONTRACT-CHANGES.md](CONTRACT-CHANGES.md).

| Say | Command | Args |
| --- | --- | --- |
| "bold that", "make that bold" | `format_bold_that` | `style: bold, scope: that` |
| "italicize that" ("italicise", "italic"), "make that italic" | `format_italic_that` | `style: italic, scope: that` |
| "underline that" | `format_underline_that` | `style: underline, scope: that` |
| "bold on" / "start bold", "bold off" / "stop bold" / "end bold" | `format_bold_on`, `format_bold_off` | `scope: "on"` / `"off"` (quoted in the YAML: bare on / off are YAML 1.1 booleans) |
| "italics on" / "italic on" / "start italics", "italics off" / ... | `format_italic_on`, `format_italic_off` | as bold |
| "underline on" / "start underline", "underline off" / ... | `format_underline_on`, `format_underline_off` | as bold |
| "heading one" ("heading 1", "make that a heading", "make that heading one"), two, three | `format_heading_1` .. `_3` | `style: heading_N, scope: paragraph`; outside lists only |
| "normal text", "make that normal text" | `format_normal` | `style: normal, scope: paragraph`; outside lists only |
| "start list", "start bullet list", "start numbered list" | `list_start_*` | `marker`, `list_type` |
| "next item" | `list_next` | `marker` (with the level's indent in plain text), `item_number` |
| "indent", "outdent" (+ "that") | `list_indent`, `list_outdent` | `level`, `indent`; `already` for an outdent at the top level |
| "exit list", "end list", "stop list" | `list_end` | `item_empty`, `erase_chars` |

"make it bold" and "bold this" are not phrases: block 6b keeps them as toggles of the app's Bold
button, as the suite expects.

- **Lists across utterances.** The live screen model cannot read lists (it always reports
  `list_state: none`), so "next item" after "start bullet list" used to be typed as text. Part
  2's `PipelineState` now keeps the list it started in the focused field (`TrackedList`,
  `ListLevel`, whether the current item has text yet, and what plain text typed to start it)
  and reports it as the list state while the screen says none. "exit list" ends it; moving to
  another app or field forgets it.
- **Spoken punctuation** (`Dictation/SpokenPunctuation`). In dictation, "comma", "full stop",
  "period" (only as the last word: "a period of time" stays), "question mark", "exclamation
  mark" / "point", "colon", "semicolon", "open quote" / "close quote", "open bracket" / "close
  bracket" and "hyphen" become the symbol. A mark joins the word before it (opening marks the
  word after, hyphen both); the recogniser's own punctuation gives way to it; the word after
  `. ? !` gets a capital; and a mark said last replaces Block 7's automatic full stop ("dear
  john comma" types "Dear john,"). It runs after cleaning, so cleaning still only deletes words.
  An escaped utterance ("literal comma") types the word.

## Keys, numbers, windows, cut and redo

Added 2026-12-09 (review issue 5: the priority batch for the 18 Dec V1 gate). The new actions
and their args are in [CONTRACT-CHANGES.md](CONTRACT-CHANGES.md).

| Say | Command | Intent |
| --- | --- | --- |
| "press control s", "press alt tab", "press the enter key", "press f5", "press page down" | `press_keys` | `press_keys`, `args.keys` (`["ctrl", "s"]`) |
| "click 5", "click number five", "5" (command mode only) | `click_number`, `number_short` | `click_number`, `args.number`, target control `c5` |
| "show numbers" / "numbers on", "hide numbers" / "numbers off" / "clear numbers" | `show_numbers`, `hide_numbers` | `show_numbers`, `args.state` |
| "maximise window", "maximize this" | `maximize_window` | `maximize_window` on the focused window |
| "restore window", "unmaximise window", "restore this" | `restore_window` | `restore_window` on the focused window |
| "cut", "cut that", "redo", "redo that" | `cut`, `redo` | `cut` / `redo` on the focused field |

- **Key names** (`Understand/Commands/KeyNames`): control / ctrl, alt, shift, windows; letters
  (also the NATO alphabet: "control alpha"); digits as digits or words; f1 to f12 ("f 5", "f
  five"); enter / return, escape / esc, tab, space / space bar, backspace, delete / del, insert,
  home, end, page up, page down, up / down / left / right (with or without "arrow"). "plus",
  "key", "the" and "button" may sit between them. Modifiers first, then at most one other key:
  "press down down" is not a key chord. Every word must be a key name, so "press send" still
  clicks Send; when they all are, the keys win over a control of that name.
- **Numbers** are the screen model's control ids: number N is control `cN` of the snapshot.
  "click 9" with no `c9` is kind none `no_such_number`, and Block 11 is told
  `failed.no_such_number`. Nothing draws the numbers yet: show_numbers is `not_supported` until
  an overlay implements `INumberOverlay`. It must draw N at control `cN`'s rect and redraw on
  every new snapshot.
- **Off the 6b menu**: press_keys and click_number (one menu number cannot carry keys or a
  number).
- **Not done yet** from the review's list: snap, show desktop, double-click, right-click, grid,
  volume, settings, "what can I say", Shift held to force typing.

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
- **Mode state Part 2 owns.** Sleep (`pause_listening` / `wake up`) and per-app
  clean/verbatim overrides are applied as soon as Part 2 emits them. Spelling is shelved
  (7 Dec): since 9 Dec commands.yaml has no phrase that enters it, and Part 2's spelling code
  stays dormant.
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
  (stop spelling used to send `dictation`). Since 9 Dec (issue 7) no phrase sends `spelling`:
  "spell that", "spelling mode" and "stop spelling" were removed with the shelved spelling mode.
- **Sound-alikes.** A control whose name sounds like what was said (`Text/PhoneticKey`, a
  small Metaphone-style key) scores `phonetic_score` 0.85, so "click sand" clicks Send and
  "click safe" finds Save. Only when no control contains the spoken words exactly, so
  example E ("sent": Send or Sent Items?) is unchanged.
- **Sound-alike app names** (2026-12-09, review issue 3: Parakeet wrote "open nodepad" for "open
  notepad", and the `<app>` slot took only exact names, so the command was dropped). In command
  mode, words after open / launch / switch to that are no app name as heard stand for the one
  app (`known_apps` + installed) that is the same but for spacing ("note pad", full score),
  sounds the same ("nodepad", "ward" for Word) or is spelled close (similarity at least
  `control_accept`: "world" for Word, "power pint"). That scores `phonetic_score`, so Block 9
  asks "open notepad?" first; `args.heard_app` keeps the words heard. Two apps that close: no
  guess. While dictating only an exact app name makes a command, so the words are not lost to a
  question nobody asked for (`Routing/AppNames`).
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
- **Stop during a long action.** The voice and Live consoles still wait for each action's result
  before they take the next utterance (the next screen read should show what the last action
  did). The one exception (9 Dec, review issue 6): in the voice console, "stop" or "cancel"
  said alone with confidence 0.85 or more while an action runs, and no question waiting, goes to
  the bus at once like the bar's stop button (`VoiceSession.StopsAtOnce`), so a long
  `type_text` is cancelled part way through its cancel token. Part 2 does not see those words;
  the utterance is logged when its turn comes. Below 0.85 it waits its turn as before (Block 9
  would ask, and the yes would wait behind the action). The Live console reads typed lines, one
  at a time, so it has nothing to interrupt with.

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
  "PayPal" do not count). Since 2026-12-09 also `click_number` on such a control, and
  `press_keys` with a chord that closes, sends or deletes (Alt+F4, Ctrl+F4, Ctrl+W,
  Ctrl+Shift+W, Ctrl+Q, Ctrl+Enter, Alt+S, Ctrl+D, anything with Delete;
  `SafetyOptions.RiskKeys`, on by default). `confirm.ask` carries `reason`: `confidence`, `slm`,
  `close_window`, `risky_control` or `risky_keys`. Below 0.60 they are still dropped.
  `SafetyOptions.RiskWords` is empty unless the caller passes the list; Assistant.Live and
  Assistant.Act.Try do.
- **One action at a time, in order.** `stop` jumps the queue and cancels the running action,
  the queue and any pending question. Timeouts: 3 s, 10 s for `open_app` (`timeout`,
  `app_not_responding`). The executor never throws; anything unexpected is `failed`,
  `exception`.
- **Pre-flight checks** before every OS action except `open_app` and `switch_app`:
  `focus_changed` (the app in front must be the one the intent was made for: the app of its own
  snapshot, which the screen model keeps among its last 16, so a command queued behind typing is
  still checked after the focus watcher or the next utterance has read the screen again; after an
  earlier step of the same utterance opened, switched to, closed or minimised a window, the app
  that step left in front; after a "yes" whose snapshot is gone, the screen Block 9 asked on;
  skipped and logged only when no screen names the app), `elevated_window`, `keys_held` (waits
  300 ms), `terminal_enter`, and `not_enabled` for a control. A blocked action makes no OS call.
- **Actions.** toggle, invoke, expand, collapse, focus, scroll, open_app (Notepad, Word, Edge,
  File Explorer, Settings; an open window is switched to), switch_app, minimize_window,
  close_window, copy, paste, undo, go_back, select all, new_line, new_paragraph, type_text, delete
  of the last dictation ("make that a command", "scratch that": Backspace x the logged length),
  list_start, list_next, list_end, indent, outdent, format (see below), press_keys,
  click_number (an invoke of control `cN`), maximize_window, restore_window, cut (Ctrl+X,
  verified by the clipboard), redo (Ctrl+Y), and the internal ones (pause_listening, set_mode,
  captions_toggle, show_changes, ask_user). `not_supported`: restore (v1's, a field action),
  any other delete, select without scope `all`, lists and format in a terminal, normal text
  outside rich text, and show_numbers until a numbers overlay is built (`ActPlatform.Overlay`,
  `INumberOverlay`).
- **Lists and formatting** (2026-12-09, review issue 4; `format` is in
  [CONTRACT-CHANGES.md](CONTRACT-CHANGES.md)). A rich-text field (Word, Outlook) gets the
  editor's own keys and auto-format; anything else gets Markdown typed in.
  - list_start: Enter first only if Block 10 just typed there, then the marker (`* `, `1. `),
    which Word and Outlook turn into a list. list_next: Enter, plus the marker in plain text.
    list_end: Enter twice, or once if the item is still empty; in plain text an empty item's
    marker is erased instead (`args.erase_chars`). indent / outdent: Home, Tab or Shift+Tab,
    End; in plain text Home, the spaces typed or deleted (`args.indent`), End.
  - format: "bold that" selects the last dictation (Shift+Left over it, leaving out the space
    before it), presses Ctrl+B / I / U and puts the caret back at its end; in plain text it
    puts `**`, `*` or `<u>`..`</u>` around it. "bold on" / "off" press the key, or type the
    mark, for what comes next; Block 10 remembers which are on per app and field, so a repeat
    is `already`. Headings are Ctrl+Alt+1..3 (`# ` .. `### ` at the line start in plain text);
    normal text is Ctrl+Shift+N. "scratch that" after a format still removes the dictation.
  - Part 2 keeps the list it started across utterances (the screen model always reports
    `list_state: none`), so "next item", "indent" and "exit list" are commands inside it and
    text outside it. It forgets the list when focus moves to another app or field.
- **A space between dictations.** A dictation right after Block 10's own, in the same element,
  gets a leading space ("Hello." then "How are you." types "Hello. How are you."), except
  before closing punctuation, after an opening bracket or quote, and never in a password
  field. Timeouts for "scratch that" and "bold that" grow with the dictation's length.
- **Log.** `demo/output/act-log.jsonl`, one line per result with the executor's notes. Each
  line starts with `time` and `session` (10 Dec), like the voice log, so runs can be told apart. No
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
- **A click on a toggle button toggles** (9 Dec, review issue 6). Part 2 makes "click / press /
  tap / select <control>" a `toggle` (flip, no `state`) when the control has the Toggle pattern, such as
  Word's Bold (suite F11, J09). Block 10's invoke does the same if the live element has the Toggle
  pattern (click_number too): it flips it, checks the new state (`state_before` / `state_after`,
  `toggle.on` or `toggle.off`) and gives an undo. Plain buttons still use Invoke.
- **Typing is paced.** Each character goes as a Unicode key event, 25 ms apart. Windows 11
  Notepad reads injected keys late: sent in a burst, later characters all came out as the last
  one sent, and a capital could lose its Shift ("thursday"). At 20 ms it was right every time.
  100 characters take about 3 s, so type_text's timeout grows by 40 ms a character, and `stop`
  ends typing part-way. Shortcut keys pause 25 ms between keys for the same reason.
- **Every key and click is marked as ours.** Block 10 sends its own SendInput events (typing,
  shortcut keys, the Alt tap before switching windows, the fallback click) with
  `dwExtraInfo` = `OwnInput.Marker` ("VPC1", the partner's `InputMarker.Value`), so his talk-key
  hook never takes them for the user typing: holding Right Shift while Block 10 is still typing no
  longer cancels the utterance. FlaUI's `Keyboard` and `Mouse` are not used for input, because
  they always send `GetMessageExtraInfo()` and cannot carry the marker.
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
