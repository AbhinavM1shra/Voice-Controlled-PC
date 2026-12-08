# Voice demo: Blocks 1-4 -> Part 2 -> Blocks 9 + 10, spoken

Speak these on Notepad and Word with the real microphone, then paste the console output back.

```powershell
dotnet run --project src/Assistant.Voice
```

Hold **Right Shift** while you speak each line; let go when you finish. A double tap of Right
Shift switches to hands-free; `--hands-free` starts that way. The console can stay behind: the
talk key works whatever window is in front. Close Notepad and Word first. Every utterance
prints what was heard with its confidence, `mode.decision`, `intent`, `action.result`, what
Block 11 would say, and a timings line: end of speech -> transcript (decode) -> intent ->
action done. Each one is also logged to `demo/output/voice-log.jsonl`, without the words.

Block 2 ends an utterance after 300 ms of silence in command mode and 800 ms while dictating.
Part 2 sets the mode from the focus, so the console prints `(listening mode: ...)` when it
changes. If a command's confidence prints below 0.60, Part 2 does not treat it as a command: in a text
field it is typed instead, which is what the log is for. From 0.60 to 0.85 it is a command and
Block 9 asks "yes or no" first (`thresholds.confident` was 0.85 until 2026-12-08; see README,
"Field test").

| # | Where | Say | Expected |
| --- | --- | --- | --- |
| 1 | anywhere | "open notepad" | `open_app` notepad. Notepad opens with the cursor in the page; `(listening mode: dictation, Notepad ...)` |
| 2 | Notepad | "um, so the meeting is, uh, moved to Thursday" | `dictation`, typed `So the meeting is moved to Thursday.` (`removed`: um, uh) |
| 3 | Notepad | "new line" | `new_line`: Enter |
| 4 | Notepad | "next item" | no list is open, so `valid_in_state` is false: dictation, typed `Next item.` |
| 5 | Notepad | "um, select all please" | `select` all: the fillers and "please" are dropped, the rest is said alone |
| 6 | Notepad | "umm, click send" | command, but Notepad has no Send: kind `none`, reason `no_control_match`. Nothing typed or clicked |
| 7 | Notepad | "close window", then "no" | `close_window`: Block 9 always asks first (`needs_confirm`, `gate_reason` close_window). "no": dropped, Notepad stays |
| 8 | Notepad | "open word" | `open_app` word: Word opens a blank document (`/w`); dictation mode in the page |
| 9 | Word | "toggle bold" | `toggle` Bold: the B button turns on |
| 10 | Word | "this part is bold" | typed `This part is bold.` in bold |
| 11 | Word | "toggle bold" | Bold off |
| 12 | Desktop: press Win+D first | "thanks for the update" | no text field, so command mode: kind `none`, reason `no_match`. Nothing is typed. Block 11: `heard.type_that` ("Heard 'thanks for the update'. Say 'type that' to type it.") |
| 13 | Desktop | "switch to notepad" | `switch_app`: Notepad in front, dictation mode |
| 14 | Notepad | "command mode" | `set_mode` command: `(listening mode: command, ...)`, the cursor stays in the page |
| 15 | Notepad | "thanks for the update" | kind `none`, reason `no_match`; Block 11: `heard.type_that` again |
| 16 | Notepad | "type that" | `type_text` `Thanks for the update.` in the page (`args.recovery` type_that, `from_utterance_id` = row 15's) |
| 17 | Notepad | "default mode" | `set_mode` default: focus decides again, so dictation |
| 18 | Notepad | "literal select all" | the escape word: typed `Select all.` |
| 19 | Notepad | "make that a command" | two pairs. `delete` (`scope` last_dictation, `intent_id` = row 18's): Block 10 presses Backspace 11 times, `deleted.dictation {chars: 11}`. Then `select` all: the page is selected |
| 20 | Notepad | "make that a command" | used up: kind `none`, reason `no_dictation`. Nothing removed |
| 21 | Notepad: click at the end of the text first (row 19 selected it all) | "this line goes away" | typed `This line goes away.` (20 characters) |
| 22 | Notepad | "scratch that" | `delete` (`scope` last_dictation, `recovery` scratch_that): Block 10 presses Backspace 20 times, `deleted.dictation {chars: 20}`. The line is gone; nothing else runs |

Then type `:quit`. Close Notepad and Word without saving.

What to look for in the output:

- **Recovery (rows 12-22).** `type that` reuses the words of the utterance before it, so the
  intent's `args.from_utterance_id` names that one. "make that a command" and "scratch that"
  remove only what Block 10 typed for that intent, and only if nothing else acted since;
  otherwise `failed nothing_to_delete` and the text stays.

- **Heard text and confidence.** Each word's confidence too; the utterance's is the lowest word.
- **`screen: ... read in N ms from the start of speech`.** The control read starts when you start
  speaking; "ready before the transcript" means it cost nothing.
- **The timings line.** About 300 ms (command) or 800 ms (dictation) of pause plus the decode is
  end of speech -> transcript; Part 2 takes a few ms; Block 10's typing is the rest.
