# Report: stage 6, the app's own status bar

24 December 2026, branch `ui-stage-6`, made from `ui-stage-7b`. All eight steps are done, one commit each. Nothing was pushed or merged, nothing was installed, Setup.exe
was never started, the camera was never on, and `VoicePc.*`, `data/commands.yaml` and `%LOCALAPPDATA%\VoiceAccess` are as they were.

## What works

| Step | Now |
|---|---|
| **1, 2. The bar** | The app has its own bar (`src/Assistant.Bar`), with 43 of the design's 48 states. Hidden, it keeps its history. "Bar position" works. The console still uses Abhinav's bar |
| **3. Cards** | Questions with their steps, the real time and buttons that say what they do; a blue line around the button they are about; what you can say; what it heard; a missing microphone |
| **4. Camera** | "Camera on" at the top right whenever the camera runs, also without the bar; a click turns it off. Small messages for gestures. The line and the ring in the design's colours |
| **5. Updates** | The five update messages are on the bar, with their buttons |
| **6. Dictation panel** | "Show the dictation panel": Recent, All, Unsure only; Fix, Remove, It's right. A word is changed in your document, and the cursor goes back to where it was |
| **7. Marks** | "Mark words it's unsure about": dotted yellow and solid red lines in your document. They go when you scroll, type or move the window, and are back within half a second |

**Checked:** all 5,830 tests pass. 24 recordings give exactly the same words and decisions with the new bar as with the old one. A bar that hung for 24 seconds did not stop the listening, and a new one came.
20 minutes of recordings with 1,649 changes (hiding, colours, position, panel, help) left no window, handle or object behind. Memory rose from 900 to about 1,450 MB in the first ten
minutes and then stayed there; without the changes it is 1,100 MB.
Nothing took the keyboard while all states and cards were shown and every button was pressed. At rest and while listening the app costs the same with the new bar as with the old one: about 1,000 MB and 9 to 17% of one processor core. The open panel adds 30 to 45 MB.
Reading a document takes 1 to 6 ms, three times a second; typing waits 10 to 40 ms for it, and never more than 0.4 seconds.

## What is not done, or different from the design

- **Not tried by voice in a real document.** The app may only run with `--no-act`, and then it types nothing. I changed words in two kinds of text box in windows of my own, and tried the
  marks there; in Edge I tried finding, selecting and following words. **Word, Notepad and Chrome are not tried.**
- **Not tried at all:** the camera's messages, the line and the ring (the camera must stay off), and Narrator.
- Not built: Windows' permission messages (5 states), the "ready" message near the clock, the picture while dragging a file, and the green mark under a word that you have just corrected.
- A list by voice says "Started a numbered list" and then "Typed 2 words", and not "Typed a list".
- Other words, because the design's would not be true: "Send this?" (it doesn't know that it is an email), "“Headset” isn't connected", and "Paused: say “wake up” or press this sign".
  With a missing microphone it goes on with the PC's own, unless you press "Wait for it".
- The panel can't change words more than five minutes after the last dictation, or when the app doesn't say where its text is. It says so.
- One thing beside the brief: when voice control stops, it now gives itself three seconds and not one to make other apps loud again. On a busy PC one was too short.
- "Unsure" goes by the recogniser's own confidence only. The console's `--feedback` also compares with a second reading, which costs time.

## What you must decide

1. **Both new switches are off at first**, because the app then reads the text box that you dictate into. It stays in memory, for five minutes, and never a password. Should they be on, as in the design?
2. **Is five minutes right?** Longer means that words can be corrected later, and that your documents are read longer.
3. **The ✕ on the panel turns the switch off**, and the words are gone. The other way: it only hides until the next dictation.

## Please try, most important first

1. Start the app as always and dictate into **Word** and **Notepad** with both switches on. Are the lines exactly under the right words, also after scrolling?
2. On the panel click a word, **Fix**, click into the box, type another word, Enter. Does the cursor go back, and does the next dictation go on at the right place?
3. Then say **"scratch that"** after such a change. It must take away exactly the last dictation, and nothing else.
4. Dictate while the panel and a card are open, and click on them. Your words must always go to your document.
5. Say "click send" in a mail and answer once with **"yes"**, once with a click, once not at all.
6. Turn on "Face and hands": is "Camera on" there at once, and does a click turn the camera off? Do the messages for scrolling and volume come and go?
7. Hide the bar and give a command that asks. The bar has to come back, with what it heard before.
8. General: bar position "Bottom", then dark, then Windows' high contrast. Look at the cards, too.
9. Unplug the chosen headset, and plug it in again.
10. "It misheard me" for the same name twice. It must be in Your words then.
