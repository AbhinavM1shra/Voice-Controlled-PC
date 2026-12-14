# Changes of 14 Dec 2026 (branch `run-locally`)

Sections 1-9 are the changes made after commit 452d191 (the Block 5 near-command match), during live
runs with the microphone. Sections 10-12 are the three commits from earlier in the day, on top of
Abhinav's main 0e9cec0: running it on this laptop (3a6042c), a hidden window in front (4681560), and
list and mode changes that wait for the yes (a4ef80d). Each section says what went wrong, what
changed, where, and how to try it. Tests at the end of the day: Understand 1035, Act 485, Voice 184,
all passing.

The voice console has to be restarted to pick up any of this. Quit every console first (type
`quit`, or the bar's X): a running console locks its files, and a new start then runs the old build.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\run.ps1
```

---

## 1. Same-name controls are one button (Block 6)

**Seen:** "click don't save" asked "Don't save, or Don't save?" again and again. The dialog shows
the same button twice in the accessibility tree.

**Change:** controls with the same name are grouped, and the most clickable one is kept: one with
a size on screen first, then one in a dialog, then one that can be invoked, then a button.
`CommandEngine.OneOfEachName`. Two different names that are about as close still ask.

**Try:** close an unsaved Notepad and say "click don't save".

## 2. Unsure dictation of 3 or more words is held, not typed (Block 7)

**Seen:** lines heard at 0.2-0.3 confidence were typed into Notepad as nonsense.

**Change:** dictation of 3 or more words with a confidence below `thresholds.unsure_dictation_below`
(0.35, in `data/understand.yaml`) is held. The bar says "not sure what was said: say "type that" to
type it". 0 turns the hold off. `DictationEngine.IsUnsure`.

**Try:** mumble a sentence in a text field; then say "type that".

## 3. Multi-step plans no longer lose steps (Block 6b)

**Seen:** "only the first command ran, the rest were unheard".

**Causes and changes:**
- Qwen3 often writes a step's arguments and then junk (`{"keys":"escape"}}` and a stray word). The
  step was rejected, and with it the plan. Now the first complete JSON object is read and the
  rest ignored. `SlmTools.Call` / `FirstObject`.
- Step 1 starts early, while the model writes the rest. If the whole plan wrote step 1 a little
  differently ("Calculator" vs "calculator"), the rest was dropped without a word. Now the step
  already started stands and the rest follows it; a different first action is logged.
  `SlmEscalation.RestOfPlanAsync`.
- "open calculator and make it full screen" planned Ctrl+Shift+Enter instead of a maximize step,
  and key presses are not checked, so it said done. A key press nobody said, in a plan with no
  window step, becomes the window step the words ask for (maximize / minimize / restore, from a
  strict word list; never close). `SlmPlanner.AsWindowStep`.

**Still true:** Qwen3 (4B) is not consistent with long plans: it sometimes leaves steps out or adds
one that was not said. The grammar split in section 5 keeps long lists away from it.

## 4. A spoken "yes" counts from 0.70 (Block 9)

**Seen:** real yeses at 0.70-0.79 were refused again and again; one refusal dropped a plan step.

**Change:** default `--yes-confidence` 0.8 -> 0.7 (`VoiceParts.YesMinConfidence`). `--yes-confidence 0.8`
gives the old value. A "no" still counts at any confidence.

## 5. Spoken lists of commands (Block 5)

**Seen:** "Open Calculator, open Chrome, switch to Calculator, ..." ran only the first command, or
an odd one. A list was split only at "and" / "then", and Parakeet writes lists with commas and
full stops, so the whole line went to Qwen3.

**Changes** (`UnderstandPipeline.Chain`):
- In command mode a word ending in `,` `.` `;` `!` ends a part, like "and". `chain.max_commands` 4 -> 8.
- In a list said with commas or full stops, each part is handled on its own: a command the grammar
  knows runs directly; a part it does not know goes to Qwen3 alone, with its own words and
  confidence. A list joined only with "and" is all commands or one request for Qwen3, as before.
- A click after a part that changed the window ("switch to calculator, click 2") would be matched
  on a screen no longer in front, so the list stops there; the bar says "stopped here: the window
  changed, so say the rest again". The parts before it run.
- Not done: a list said in one breath with no commas or "and" at all still goes to Qwen3 whole.

**Try:** "Switch to Chrome. Switch to Calculator. Close Calculator. Start a new tab." In the console
there is a `Block 6` line for each command and no `6b: slm plan` line.

## 6. New commands: "close <app>" and "new tab" (Block 6)

- "close calculator", "close the calculator", "quit notepad": switch to that app, then close its
  window (asks first, like every close). `UnderstandPipeline.CloseApp`.
- "new tab", "open a new tab", "start a new tab": Ctrl+T (`data/commands.yaml`, id `new_tab`). A
  fixed `keys: "ctrl+t"` in a command's args is now read as a key list (`CommandCatalog.ToJson`).

## 7. The near-command match no longer swaps verbs (Block 5)

**Seen:** "close calculator" became "open calculator" (closest spelling).

**Change:** a command verb said (close, shut, minimize, ...) that is not in the guessed command
means no guess. `ModeRouter.Near`.

## 8. Questions and the rest of a list (Blocks 9 and 10)

**Seen:**
- An "open calculator?" question was still waiting when a Chrome plan ran; the late yes opened
  Calculator between the plan's steps, and Ctrl+T went to Calculator.
- "close calculator, start a new tab": the close asked, and the new tab ran before the yes.
- One stray word from the room, 2 s after a question, asked its own question and the first was gone.
- Two stray words while a list waited for a yes dropped the rest of the list.

**Changes:**
- A question from an earlier utterance is dropped when a *clear* new command runs or asks: at
  Block 9's run confidence (0.85) or more and not a near-match guess. Unsure words leave the
  question waiting and are let go. `Executor.Clear`, `DropOlderQuestion`, `Ask`.
- After a part of a list asks, the rest of the list waits. After a yes that acted (spoken or the
  bar's button) the rest runs, each part read again on the window in front, stopping at the next
  question. After a no, the 10 s, or a failure it is dropped. Stray speech no longer drops it; only
  the question going does. `VoiceSession.RunHeldAsync`.
- Not done: a "yes" said in the same breath as someone else's talk arrives as one long line and
  is not taken as an answer. Use the bar's Yes button when the room is talking.

## 9. "make it a command" with an unsure short word (Block 5)

**Seen:** "Make it a command." came at 0.95 / 0.14 / 1.00 / 0.99: "it" alone made the line 0.14,
so it was held as unsure dictation.

**Change:** "make that a command", "make it a command", "that was a command", "type that" and
"scratch that" are judged on their words of 3 letters or more, and the command they recover gets
that confidence. An unsure long word still makes them unsure. `ModeRouter.RecoveryConfidence`,
`UnderstandPipeline.Recover`.

**Open:** in the 18:13 run none of the tries matched the phrase at all: Parakeet wrote other words
(5 words at about 0.4). The log keeps no words, so which words is not known yet; the console's
`#... heard "..."` lines show them.

---

Earlier the same day, before 452d191:

## 10. Running Abhinav's main on this laptop (3a6042c)

**Seen:** his main did not run here as it was. The speech models were still in
`external\voice-controlled-pc\models`, `dotnet` is not on PATH (only in `%USERPROFILE%\.dotnet`),
and in the `--slm` check Qwen3 answered "2 + 3" on the one-number menu with junk ("ência").

**Changes:**
- The speech models (Parakeet TDT 0.6B v2 int8, Silero VAD) moved to `models\` at the repo root,
  where his code looks. All 5 files match his pinned SHA-256. The live-captions model
  (FastConformer) is not here.
- `scripts\run.ps1` finds `dotnet` on PATH or in `%USERPROFILE%\.dotnet`, sets `DOTNET_ROOT`, and
  passes its arguments on. A line in `README.md` points to it.
- Qwen3 thinks before it answers, so a one-token menu answer came out empty or as junk. The menu
  request to the tool model now sends `chat_template_kwargs.enable_thinking: false`: "5" in 50 ms.
  `OpenAiCompatibleAssist.ChatAsync`. Phi-4 requests are unchanged.
- One speech test plays Parakeet's own `0.wav`, which says "portrait", not "nightfall"; it now
  expects that when there is no live-captions model. `SpeechModelIntegrationTests`.

**Try:** `powershell -ExecutionPolicy Bypass -File scripts\run.ps1 --slm` starts the model server
and answers 5.

## 11. A hidden window in front (Blocks 10 and 12, 4681560)

**Seen:** after one real "close this window" on Copilot, five more each said "closed" in 0 ms,
with the screen read as `Copilot ""` and 65 controls, while the windows on screen were never
touched. Copilot hides its window instead of closing it, and Windows leaves that hidden window as
the active one until you click or Alt+Tab.

**Changes:**
- When the active window is hidden, "the window in front" is the top window you can see. It is
  never the desktop, the taskbar, the Voice Island, a tool window, or a window of the voice app itself.
  `IWindowManager.SeenInFront`, `FrontWindows`. The screen read, `ui_find`, the app in front after
  a step, and the voice-console guard all use it.
- Before acting, if that window belongs to the app the command was for, it is brought to the
  front first, so the keys and the window lookup go to it. If it belongs to another app, the
  command is blocked as `focus_changed`. `PreFlight.CheckAsync`.
- Closing a window that was already hidden reports "couldn't find it" (`target_gone`), not
  "closed". `CloseWindowHandler`.

**Try:** "open calculator", "open copilot", "close this window" and yes. Then "close this window"
again: it asks "Close Calculator?" and closes it.

## 12. List and mode changes wait for the yes (Part 2, a4ef80d)

**Seen (12:04 run):** "exit list" heard at 0.76 asked first, and the yes was not taken. The list
had already ended in Part 2, though, so the next four "exit list" (three at 0.99) were "not valid
here", and "exit the list" went to Qwen3, which asked to close Notepad. "Pause listening" asked
first was already asleep before any answer.

**Change:** Part 2 still makes a command's change at once, so later parts of the same utterance
see it. Now `UnderstandPipeline.Settle` undoes the change while Block 9 asks, and makes it again
only when the command runs (done, already, failed or timeout).
- A no, the 10 s, `blocked` or `not_supported` leave it undone.
- A command refused because it would act on the voice console is undone too (`NotSent`).
- This covers being asleep, command or dictation mode, the dictation style, the list, and the last
  dictation (so "scratch that" still works after a refused command).
- A part of the state that something else changed meanwhile keeps that newer change.
- `PipelineState.Save` / `Move`. `VoiceSession.Settle` runs after every send, yes, no and console
  refusal, the held list parts of section 8 included. A yes that puts it to sleep or changes the
  mode updates the bar at once.

**Try:** in Notepad, "start numbered list", "milk", "exit list". If it asks, say no: the list stays
open and "exit list" works again. If "pause listening" asks, it still hears you until the yes.

---

## Files

- Data: `data/commands.yaml` (new_tab), `data/understand.yaml` (chain.max_commands, unsure_dictation_below, near-phrase floor).
- Understand: `UnderstandPipeline.cs`, `PipelineState.cs`, `Routing/ModeRouter.cs`, `Commands/CommandEngine.cs`,
  `Dictation/DictationEngine.cs`, `Assist/SlmTools.cs`, `Assist/SlmPlanner.cs`,
  `Assist/SlmEscalation.Planner.cs`, `Assist/OpenAiCompatibleAssist.cs`, `Config/*`.
- Act: `Execution/Executor.cs`, `Platform/Interfaces.cs`, `Platform/Windows/Win32WindowManager.cs`,
  `Platform/Windows/LiveScreenModel.cs`, `Resolve/PreFlight.cs`, `Handlers/WindowHandlers.cs`,
  `Handlers/OsHandler.cs`, `NativeMethods.txt`.
- Voice: `VoiceSession.cs`, `VoiceParts.cs`, `Program.cs`, `BarFeed.cs`, `BlockLines.cs`.
- Running: `scripts/run.ps1`, `README.md`; the speech models in `models/`.
- Tests in each of the four test projects, among them `HiddenForegroundTests` (Act),
  `StateFollowsWhatRanTests` and `SlmToolCallTests` (Understand), and `SpeechModelIntegrationTests`
  (VoicePc).
