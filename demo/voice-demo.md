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
changes. If a command's confidence prints below 0.85, Part 2 does not treat it as a command
(rule 2f: the threshold stays put). In a text field it is typed instead; that is what the log
is for.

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
| 12 | Desktop: press Win+D first | "thanks for the update" | no text field, so command mode: kind `none`, reason `no_match`. Nothing is typed |

Then type `:quit`. Close Notepad and Word without saving.

What to look for in the output:

- **Heard text and confidence.** Each word's confidence too; the utterance's is the lowest word.
- **`screen: ... read in N ms from the start of speech`.** The control read starts when you start
  speaking; "ready before the transcript" means it cost nothing.
- **The timings line.** About 300 ms (command) or 800 ms (dictation) of pause plus the decode is
  end of speech -> transcript; Part 2 takes a few ms; Block 10's typing is the rest.
