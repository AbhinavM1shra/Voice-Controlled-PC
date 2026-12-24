# Brief for Claude Code: stage 6, the new status bar and its cards

Written 24 Dec 2026, from the code on `ui-stage-7`. Stage 7 is finished and checked. Work on a new branch **`ui-stage-6`**, made from `ui-stage-7b`
(b93808e2). One commit for each step, with tests, all green.

**First of all:** the pictures are in `design/stage-6-screens.zip`. Unpack it into `design/ui-v8` (it holds the folders `commands`, `dictation`, `every-start` and
`face-and-hands`, 96 files), check that they are there, delete the zip, and commit the pictures and this brief by name.

Krish decided on 24 Dec that all UI is made on our side. So the app gets a bar of its own. Abhinav's bar stays in the code, unchanged, and the console goes on using it.

`docs/fixes-1-brief.md` comes after this stage. Do not start it.

## Rules

- Never push, merge, or change `main`, `vision-lane`, `VoicePc.*`, `external/` or `data/commands.yaml`.
- Run the app only with `--no-act` and a `--user-folder` under `logs/ui-stage-6/`. Never touch `%LOCALAPPDATA%\VoiceAccess`. Never turn on the camera. Install nothing, and never run
  Setup.exe: this is a laptop of the company, and IT has not agreed yet.
- No spoken words in logs or git. No new packages.
- The words stay simple and short, as in the design. If something is unclear, choose what is easiest to undo, and write it in the report.

**The three things that must never break:**

1. Nothing in this stage takes the keyboard focus, also not when it is clicked. If it did, dictation would go to the wrong place. The one exception is the box in step 6, point 3.
2. A slow or broken bar never holds up listening, typing or the engine.
3. Clicks beside the bar and the cards reach the app below.

## The design

- The bar, all states, light and dark: `design/ui-v8/controls/11-status-bar`
- On the screen, with cards: the new folders `commands` (16), `dictation` (7), `every-start` (7) and `face-and-hands` (08 to 19) in `design/ui-v8`
- Update messages: `design/ui-v8/updates`

The pictures of `commands`, `dictation` and `face-and-hands` show the part from 40 to 1440 px across and 0 to 780 px down. The numbers in the layout files count from the top left of the whole screen.
The app windows and the dark background in the pictures stand for the user's own desktop: do not build them.

## How it works today

- `BarFeed` (ours) turns what happens into Abhinav's `SpeechEvent`s. `BarKeeper` (ours) opens and closes the bar through `IBarWindow`: only `Post`, `Closed` and `DisposeAsync`. `EngineParts` makes his `FeedbackBar`.
- His public `FeedbackModel` decides what is shown, as one `BarState`. `BarController` and `IslandWindow` draw it. Both are internal.

So the new bar needs no change in his code: it uses `FeedbackModel` and draws `BarState` in another way.

## Step 1: the new bar's place

1. A new project `Assistant.Bar` (WPF): the bar's window, the cards, and what `BarController` does today. It uses `Assistant.Theme` and `VoicePc.Feedback`. It has its own UI thread, as his bar has.
2. The engine does not know it: the app hands it in through `EngineHost`, as it does with `HostWindow`. Without one, as in the console, the engine opens Abhinav's bar as today.
3. Hiding and showing keep the same bar, with its history and sounds (request 6 in `docs/requests-for-voicepc.md`). A hidden bar still plays sounds and still speaks to screen readers. `BarKeeper`'s rule stays: a question or a warning brings it back.
4. The bar follows "Appearance" in the app, also when Windows or the user changes it while it runs, and high contrast.
5. Until step 3 is done, a debug option can still show the old bar in the app, to compare. Take it out at the end.

## Step 2: all states of the bar

One fixed width of 560 px, 64 px high: an icon, a title, a small line under it, sometimes a button, and the chip on the right ("Commands", "Dictation", "Pointing", "Asleep", "Off").

1. Make a table in code, tested row by row: from `BarState` and our own extra facts (below) to icon, title, small line, button and chip. The design's sheet has 48 states. Leave out the five about
   permission messages; they are a later stage.
2. Some states need facts that his events don't carry: the app that text goes to, how many words were typed, the volume, that the user smiled, that two people are in view, why the camera went off. `BarFeed` is ours: let it say these in
   events of our own, next to his, never instead of them. His bar must go on working from his events alone.
3. Too long a text ends in "…" and the whole of it is in the tip and for screen readers. It never makes the bar wider.
4. The microphone starts and stops hands-free, or wakes it. "Undo" does what "scratch that" does, "Stop" what the stop button does today. Help, history and close appear when the mouse is over the bar.
5. The sound level moves only while it listens. With Windows' animations off, nothing moves by itself.
6. **Bar position** on the page General: "Top" or "Bottom", at once. At the bottom it sits above the taskbar, and cards open upwards. It stays on the main screen, sharp at 100, 150 and 200%, also after the screens change.

## Step 3: the cards

1. **Question** (`commands` 04, 10, 13, `dictation` 06): title, what will happen, two big buttons, the time that is left, and what can be said. The time is the real one, today 10 seconds. A plan lists its steps. The button on the right says what it does
   ("Yes, send"), not only "Yes". Today `BarFeed` makes one sentence of all this, so give the card the parts: what, in which app, the steps, why it asks.
2. A yes or no by voice, by thumb and by click takes the same way as today. "Yes" never runs twice, and a click after the time is over does nothing. A question that needs a spoken yes says so (`face-and-hands` 14).
3. The button it asks about gets the blue outline on the screen while it asks, and so do the choices of "which one" (`commands` 04 and 11). When the window moves or closes, the outline goes.
4. The card opens under the bar. If it would cover the outlined button, it moves aside.
5. **What you can say** and **What it heard** (`commands` 07 and 08): the first is made from `BarHelp`, as today, so it never shows a command that doesn't work. Both scroll when they are long. Closing the app clears the second.
6. **Your headset isn't connected** (`every-start` 03), when the chosen microphone is missing. Without an answer it takes the PC's own microphone.
7. The numbers and the grid on the screen get the design's look (`commands` 12). `NumberOverlay` is ours.

## Step 4: camera and gestures

1. **"Camera on"** at the top right, whenever the camera runs: also when the bar is hidden and when the app's window is closed. A click offers "Turn the camera off". It replaces the camera dot in the app. No setting hides it: Krish closed the window today, and did not
   know why the camera was still on.
2. The small message at the bottom when a gesture does something: "Scrolling down", "Volume 60%", "Next app: Mail" (`face-and-hands` 10 to 15). One at a time, gone after about a second.
3. The outline of the button that the head points at, and the ring for clicking by holding still, in the design's colours (08 and 09). `OverlayHost` is ours; the console keeps its look.

## Step 5: update messages

`updates` 01, 02, 05, 08 and 09 come to the bar, with their buttons. Stage 7 put them on the page Updates and in the icon's menu; there they stay, too. Card windows from stage 7 open where the other cards do.

## Step 6: the dictation panel

"Show the dictation panel" and "Mark words it's unsure about" on the page Dictation work from now on. Design: `dictation` 02 to 04.

1. `DocumentTracker` and `Assistant.Feedback` already follow typed words and know how sure each one was, for the console's `--feedback`. Use them, and make a new window in the app's look. **Do not turn on the rest of `--feedback` in the app:** there, dictation that is
   normally held back is typed, and words are written to a log. Neither may happen here.
2. The panel: Recent, All, Unsure only. Fix, Remove and It's right for the chosen word. Words stay in memory only, and go when the app closes, or when the panel is switched off.
3. **Change a word** (03): up to three suggestions, from the user's own words and earlier corrections, and only when they sound alike. No suggestion is better than a silly one. Then a box to type in: this is the one place that takes the keyboard, and only after a click into that box;
   afterwards the user's app gets it back at the same place.
4. "It misheard me" lets the app learn the word, by the rules of "Learn names you correct" and only when that is on. "I changed my mind" teaches nothing.
5. Never in password boxes, and never while the app is paused. The document is only read while one of the two switches is on and something was dictated in the last few minutes. Measure what it costs.

## Step 7: marks in the text itself

The dotted yellow and the solid red line under unsure words in the user's own document (`dictation` 02), drawn over it by a window that lets every click through.

- Only where Windows tells where a word is on the screen (UI Automation's text rectangles). Elsewhere there are no marks, and the panel has them. Never guess a place.
- They move or go within half a second when the user scrolls, types, or moves the window, and are never drawn over another window.
- This is the hardest step. If it can't be made good in about two hours, leave it out, hide nothing that works, and say in the report what is in the way. The switch then counts for the panel only, and its small text says so.

## Step 8: check it

1. All states and cards as pictures, light, dark and high contrast, at 100 and 150%, next to the design, as `--screens` does. Look at them yourself.
2. A test that the window in front and the keyboard focus stay the same while every state and card is shown and every button is pressed (except step 6, point 3).
3. Recordings with `--play`: the same words and decisions as before this stage, and the bar shows the right thing for each.
4. A bar that throws an error or hangs: listening goes on, and the bar comes back or says that it can't.
5. Memory and processor with the bar at rest, while listening, and with the panel open, next to the old bar's.
6. 20 minutes with recordings, hiding, showing, and changing the colours: nothing left over.

## The end

All tests green. Update the READMEs, and mark request 6 for Abhinav as no longer needed. Then write `docs/stage-6-report.md`, on one page: what works, what is left out and why, what Krish has to decide, and 8 to 10 things he should try by hand, the most
important first. Then stop.

**Not in this stage:** Windows' permission messages, the set-up screens for Face and hands (`face-and-hands` 01 to 07), and the "Ideas for later".
