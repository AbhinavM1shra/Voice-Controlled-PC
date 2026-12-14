# Changes of 14 Dec 2026 (branch `run-locally`)

These are the changes made after commit 452d191 (the Block 5 near-command match), during live
runs with the microphone. Each section says what went wrong, what changed, where, and how to try it.
Tests at the end of the day: Understand 1035, Act 485, Voice 184, all passing.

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

## Files

- Data: `data/commands.yaml` (new_tab), `data/understand.yaml` (chain.max_commands, unsure_dictation_below, near-phrase floor).
- Understand: `UnderstandPipeline.cs`, `Routing/ModeRouter.cs`, `Commands/CommandEngine.cs`,
  `Dictation/DictationEngine.cs`, `Assist/SlmTools.cs`, `Assist/SlmPlanner.cs`,
  `Assist/SlmEscalation.Planner.cs`, `Config/*`.
- Act: `Execution/Executor.cs`.
- Voice: `VoiceSession.cs`, `VoiceParts.cs`, `Program.cs`, `BarFeed.cs`, `BlockLines.cs`.
- Tests in each of the three test projects.
