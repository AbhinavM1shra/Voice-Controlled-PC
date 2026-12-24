# What is left after the second night

25 December 2026, branch `ui-night-2`. The two reviewers read the code at b4383a1; what is not here any more is fixed. The short report is `night-2-report.md`.

## Known, and left as it is

- **"Undo" and "scratch that" go by the number of letters.** They take away as many as were typed, also when you have typed on or moved the cursor since.
- **A command inside a dictation.** "Can you open the window for a minute?" is taken as a request in dictation mode, and not typed. See the report: it is for Krish to decide.
- **Buttons with the same name.** The second of two with the same name and kind, in the same part of the window, never gets a number (`Landmarks.Choose` in `LiveScreenModel.cs`).
- **The speech model repeats itself at times.** One voice's "Click Bold" was heard once as "click click click … Click Bold". Nothing was clicked.
- **"What you can say" is longer than the screen** and can't be scrolled by voice.
- **The cross of the dictation panel** turns its switch off for good, and doesn't say so.
- **"Pointing is on"** is shown on the bar only while it is not listening.
- **Quitting while the models are being moved** leaves the copies that were made so far in the new folder, and nobody deletes them. The app goes on with the old folder, so only space is lost.
- **Fixed, but without a test of its own**: gestures older than 5 seconds are not done any more; the camera's own dot is there when the bar has failed for good.

## Not connected yet, in the whole app

I looked at every page, card and dialog. **No button that a user can see says "Not working yet" any more.** That tip is left for design parts that the real app hides. These rows say "Coming later" and can't be switched on:

| Where | What | What it waits for |
|---|---|---|
| Permissions | Let me answer without the mouse · How I say allow · When another app asks | A signed app that Windows lets answer its own questions |
| Privacy, and set-up | Use my data to train your models | A server, and a text that a lawyer has read |
| Profile | Use Windows PIN, face or fingerprint | Only work: Windows can do it |
| Profile, and sign-in | Sync with other devices | A server and accounts |
| Updates | Update automatically · Check for updates · Try new versions early · Ask before big downloads | An address for new versions |
| Privacy | Update checks | The same address |
| Features, set-up | A model that isn't on this PC | An address for downloads. "Get from a folder" works |

Hidden, because the words would not be true: "Add another person", "Change" at "Always allowed", "Fix repeated mistakes for you" (it is the same as learning names), "Smart steps" (a part of longer requests), "Recordings of your voice", "Never changes", "Say it to test", "Play a sound", "Install from a file".
