# Brief for Claude Code: the evening and night of 24 December

Written in the evening of 24 Dec 2026. Krish can't test now and is not at this PC while you work. This is everything that can be done without him. Work on a new branch
**`ui-night-2`**, made from `ui-fixes-1` (6cb0071e). Do the parts in this order. At least one commit for each part, with tests, all green.

**Why part 1 comes first:** nearly 5,900 tests pass, but nearly all runs of the app were with `--no-act`. Nobody has seen it click and type for real since the new windows, the new bar and the
dictation panel are there. That is the biggest risk now.

## Rules

- Never push. Never change `main`, `vision-lane`, `VoicePc.*`, `external/` or `data/commands.yaml`. Merging only as part 5 says.
- `%LOCALAPPDATA%\VoiceAccess` holds Krish's own words. Never write to it. Always a `--user-folder` under `logs/night-2/`.
- Never turn on the camera or the microphone. Install nothing. Never run Setup.exe. This is a laptop of the company: change no setting of Windows, also not the one that locks the screen.
- Real clicking and typing only in part 1, and only as it says. Everywhere else `--no-act`.
- No spoken words in logs or git. No new packages. What you build goes under `logs/`, below 5 GB.
- Stop only programs that you started. If the battery is below 30% and it is not charging: commit, write down where you are, and stop.
- If something is unclear, choose what is easiest to undo, and write it in the report. If a part can't be done, say why and go on with the next one.

## Part 1: click and type for real, in a window of our own

1. A small test program in `tests/`, never shipped: a window with named buttons (Bold, Italic, Send, Delete, and two that have the same name), a tick box, a list, a text box of one line and one of many lines. It writes down
   what was clicked, and what stands in its boxes. **Not Notepad, Word or a browser:** those can open Krish's own files.
2. The app acts for real only in that window. Build on `PracticeRules`: a Debug-only option that names the test program's process. When any other window is in front, nothing is pressed, typed or clicked, and the run stops with a
   message. Keys and actions that reach beyond the window never happen: volume, brightness, switching or closing apps, the Windows key, lock, files, web searches. First test this fence itself, with `--no-act` and stand-ins, before the first real click.
3. Speech comes from recordings and the voices of Windows with `--play`. When somebody uses the mouse or the keyboard, stop at once and wait until it is free again. When the screen is locked, go on with the parts
   after this one, look now and then whether it is unlocked, and come back. If it stays locked, say in the report which rows were not tried. Never count a row that didn't run for real.
4. Try each of these at least 10 times, with the new bar on, and count:

| | What | Right when |
|---|---|---|
| a | "Dictation mode", two sentences | exactly these words are in the box, nothing is missing or double |
| b | "Scratch that" | exactly the last sentence is gone |
| c | "Command mode", "click Bold" | Bold was clicked once |
| d | "Show numbers", a number | that control was clicked once |
| e | "Click this", with the mouse on Italic, and on an empty place | Italic was clicked once; the message appears |
| f | "Click send", then "yes", then "no", then no answer, then a click on the card | Send was clicked once after “yes” and once after the click on the card, and never else |
| g | "Stop" while a long sentence is being typed | typing ends within half a second |
| h | The dictation panel: fix a word, take one out, then "scratch that", then dictate on | the text is what one expects, and the caret is where it was |
| i | Marks under unsure words, also after scrolling and moving the window | each line is under its word (compare a picture of our own window) |
| j | Two sentences with a card open, and clicks on the bar and the card in between | all words are in the box |

5. Fix what fails, with a test for each. If a fix would be large or could change what is heard, write it down and leave it.

## Part 2: read it all again with fresh eyes

Let two reviewers who haven't seen this work read everything that is new since `ui-stage-5`, each on their own. One looks for harm: a word or a click in the wrong window, deleting files, the camera or microphone on without a sign,
words in logs, something that never ends. The other looks for what a user would stumble over: a message that isn't true, a button that does nothing, a state without a way out, words that are hard to understand. Check every finding yourself, fix the real ones with a
test, and list the rest.

Two things to look into for sure:

- Memory rose from 900 to about 1,450 MB while the bar, the panel and the colours were changed again and again. It stopped there, but find out what holds it.
- Four tests with a time limit fail now and then while the PC is busy. Make them reliable without making them meaningless. "Stop" cancels typing is one of them: be sure that this is only the test.

## Part 3: set-up for Face and hands, and the gesture guide

The design is in `design/face-set-up-screens.zip`. Unpack it into `design/ui-v8/face-and-hands` (21 files: 01 to 07), check, delete the zip, and commit the files by name.

1. 01 to 05: what to use, "Can it see you?", the five dots for the head pointer, one gesture of the face, one of the hands. They open from "Set up again" on the page Face and hands, and after `25-face-and-hands` in set-up. They use the measuring that the
   vision lane already has; its own screen from the console stays for the console.
2. "I can't make this one" leaves that gesture off. "Not now" and closing always end the measuring, and turn the camera off if it was off before. After Finish the pointer works at once.
3. 06, the gesture guide: opens from the page Face and hands. It shows which gestures are really on, and is made from the same list as "Change gestures", never from a second one.
4. 07 when the PC has nothing that can run the models.
5. All of it by voice and by keyboard, too. Made-up faces and hands and recorded streams in the tests, never the camera.

## Part 4: small things that are left

- After a list by voice the bar says "Typed a list".
- The green mark under a word that has just been corrected, for a few seconds.
- The message near the clock when it is ready after Windows has started it (`every-start` 01), once per start.
- Look for "Coming later", "Not working yet" and buttons without anything behind them in the whole app. List each one and what it waits for.

## Part 5: a trial merge with Abhinav's code, thrown away afterwards

Krish allows this, only as a trial: `git fetch abhinav` (reading only), a second working folder under `logs/night-2/merge-try`, and a branch there that is deleted at the end. Never push, and change nothing on our branches.

Merge his newest `main` into a copy of ours. Write `docs/merge-plan.md`, on one page, for Krish and Abhinav: what is new in his code since e300f717, which files conflict and why, which of them are easy, whether it builds and the tests pass after the easy ones,
which questions the two must answer together, and in which order you would do it. Say, too, which language model his code expects, and whether that fits what our app asks (a plan in steps from Qwen3-4B). Then delete the folder and the branch.

## Part 6: a new test kit

Version 0.2.0 with `scripts/make-setup.ps1` and `scripts/make-test-kit.ps1`, from the last commit. Only build it. Delete the 0.1.0 files in `logs/setup` and `logs/test-kit`.

## The end

All tests green. Bring `docs/test-by-hand.md` up to date with what changed. Then write `docs/night-2-report.md`, on one page: the table of part 1 with its numbers first, then what was fixed, what is left, what Krish has to decide, and what he should try first.
Then stop.
