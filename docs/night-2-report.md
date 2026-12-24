# Report: the second night, 24 to 25 December 2026

Branch `ui-night-2`, made from `ui-fixes-1`. All six parts are done. Nothing was pushed or merged into our branches. No camera, no microphone, nothing installed, Setup.exe never run, `VoicePc.*` and `data/commands.yaml` unchanged.

**All 6,042 tests are green** (25 December, 02:02), and 2 are skipped as before. After that I changed one more line and added two tests for it. The parts that use it ran again, all green.

## Part 1: real clicks and typing

The whole app heard Windows' own voices and really clicked and typed, in one small window of ours. A fence in the code lets it act only there. I put another window in front twice: nothing arrived in it, and the app ended.

| | What | Tried | Right | What went wrong |
|---|---|---|---|---|
| a | Two sentences | 10 | 9 | one voice's "the" was heard as "a" |
| b | "Scratch that" | 10 | 10 | |
| c | "Click Bold" | 10 | 10 | |
| d | A number | 10 | 10 | in the first ten tries only 8: see "Numbers" below |
| e | "Click this" | 10 | 10 | |
| f | "Click send" (four answers each) | 10 | 10 | |
| g | "Stop" while typing | 10 | 10 | |
| h | The panel | 11 | 11 | |
| i | Marks under words, also after scrolling and moving the window | 10 | 10 | |
| j | Clicks on bar and card while dictating | 10 | 9 | the same "the" as in a |

- The two things that I could not explain in the evening (a word without a line, a card that closed by itself) were mistakes of my test program.
- Rows a to h ran before the last small changes. After them I tried h and j once more, and i ten times.
- 82 earlier tries, in the evening, found some of the faults below.
- For g, pasting was turned off. Normally text over 40 letters is pasted at once, so there is nothing to stop.
- Real speech, real apps and the camera were not part of this.

## Fixed, nearly all with a test

1. **The panel could change another window.** "Fix" or "Remove" could type or press Delete in the window of your last words. Now it stays where the word is.
2. **Gestures could stay off after set-up.** When nobody was in view at the end of a dot, measuring the head never ended, and all gestures waited for it. This may be why some were missing on the morning of 24 December; I can't prove it.
3. After "scratch that", the next sentence was glued to the one before ("Friday.Our").
4. The marks under words stayed away until the next start when the PC had been busy for two seconds. Now they come back after 30 seconds.
5. Words said at a password box could show on the bar, and the log of the installed app had the names of what was clicked.
6. Moving the models could delete the good file when another one had its name. A wrong download was fetched again at every start.
7. The tests with a time limit wait for what they need now, and not for a time. One still failed in the run before the last, and is corrected; in the last run none did. "Stop" was only the test: for real it took 0.1 s.
8. About 20 texts and small things: bar lines wrap, cards that nobody asked for go after a minute, "wake up" is only offered where it works.

## New

- **Set-up for Face and hands**, step by step, and the **gesture guide**. Not tried with a camera yet.
- "Typed a list in Word" after a list by voice. A green line for four seconds under a word that was put right. A message near the clock when Windows has started it and it is ready. These three are only checked by tests, not by eye.
- `docs/merge-plan.md`: Abhinav has pushed nothing new since 23 December, and our branch goes into `main` without a conflict.
- **Test kit 0.2.1** in `logs/test-kit`, 779 MB, not signed and never run. It takes the place of the 0.2.0 that I built at 01:23, because that one could press the wrong button. **If you have copied 0.2.0 already, please don't use it.** The files of 0.1.0 and 0.2.0 are deleted.

## Memory

Found: it wasn't our objects (12 MB), but what Windows keeps for drawing the bar, the panel and the cards with the graphics card. These small windows are drawn without it now.

| | Before | Now |
|---|---|---|
| At rest | 940 MB | 880 MB |
| Bar, panel, colours and cards changed again and again | 1,130 MB | 940 MB |

Measured for one minute each, with much faster changes than on 24 December, and without the language model and the camera. At rest the processor time is the same; each change costs about twice as much.

## Numbers on buttons with the same name

Krish decided on 25 December: yes, but measure first. While measuring I found something worse, and fixed it first.

- **A number could press the wrong button.** With a "Delete" in every row, the number stood on the row nearest the middle, and the first "Delete" in the window was pressed. The same with "click delete". It was right only when the app gives each button an internal name of its own. Abhinav's `main` has the same fault. Now the one at the place of the number is pressed, also when the window was moved. When none is there, nothing is pressed. After a question it is still the right one, also when much has happened before the "yes".
- **The language model is told exactly the same as before.** I compared 676 sentences of the planner benches, with twice and with ten times as many buttons: not one letter differs, for the short planner and for the older one. I had written here that its lists would get longer. That was wrong: equal names were left out there already.
- So **each button now has its own number**. In the three windows that were open, that made five more numbers in one of them and none in the others.
- Tried for real in our own window: 10 of 10, and "Share 2" twice among them. Not tried yet: a real list with many rows (number 4b in `docs/test-by-hand.md`).

## The message from Windows in the night

"Assistant.App.Tests.exe, unknown software exception (0xe0434352)" was **my own program that measures the memory, and not the app**. Windows' log has it at 01:00:30; the message stays until somebody closes it.

- **Which run:** the first one for the table above, three copies at once. All three ended right at the start, before anything was measured. The numbers are from the runs after it.
- **Why:** this program starts the engine by calling a method of the app by its name (`RealVoice.Make`). On the evening before I had given that method two more values, and the program still gave the old number. No compiler sees that.
- **The app can't fail this way:** it calls none of its own methods by name. So there was nothing to fix in it.
- I saw it at 01:05, corrected my program and measured again, but I didn't write it down here. That was a mistake.
- The test program for the real clicks had ended like this once, too (24 December, 20:30). It now says what went wrong as text, without a message from Windows.

## For you to decide

1. **In dictation mode, should "Can you open…" be typed?** Now it is a request, and the bar offers to type it. I suggest leaving it until you have tried it for a week.
2. **Should hand gestures wait while you speak?** Those of the face do, those of the hand don't. I suggest leaving it: thumbs up is an answer.

## Try first

Round 2 in `docs/test-by-hand.md`, number 8: Face and hands, "Set up again". It is the largest new part, and no camera has seen it.

What is left is in `docs/night-2-findings.md`, with a list of everything that says "Coming later" and what it waits for.
