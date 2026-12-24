# Test by hand

For Krish, whenever there is time. Brought up to date on 25 December 2026, after the second night. Rounds 1 and 2 take about 15 minutes each. Close important documents first: the app really clicks and types.

My own tries in the night used Windows' voices, no camera and only one test window. So your voice, your camera and real apps are what is missing. **Begin with round 2**: its set-up is new, and nobody has seen it with a camera.

**Start** (PowerShell):

```
cd $HOME\Desktop\voice
powershell -ExecutionPolicy Bypass -File scripts\app.ps1 --skip-set-up
```

Write down for each number: ok, or what you saw, and the time.

## Round 1: voice only. Face and hands is off

| # | Do this | This should happen |
|---|---|---|
| 1 | Hold Right Shift, say "open notepad" | Notepad opens |
| 2 | "Dictation mode", then two sentences | They are typed |
| 3 | "Scratch that" | The last one goes away |
| 3b | Dictate a sentence, type a word by hand after it, "scratch that". The same with "undo". Do it in Notepad, in Word and in a text box in the browser | Nothing goes away, and the bar says why |
| 3c | Delete that word by hand again, "scratch that" | Now the dictated sentence goes away, and nothing else. If the bar says "I can’t read this box", write down which app |
| 4 | "Command mode", "show numbers", then a number | It clicks that button |
| 4b | In a window where the same button is in every row (a list of mails or files): "show numbers", then the number of one further down | Each row has its number, and exactly that one is clicked |
| 5 | Put the mouse on a button, say "click this" | It clicks |
| 6 | "Close this window", then "no" | It asks, and Notepad stays open |
| 7 | "Set the volume to 50" | The volume is 50% |

## Round 2: Face and hands is on

| # | Do this | This should happen |
|---|---|---|
| 8 | Page Face and hands, "Set up again", and go through all pages. Look away for a few seconds at one of the dots | It waits, and goes on when you are back. The head pointer reaches all corners afterwards |
| 8b | Page Face and hands, "Gesture guide" | Each picture fits what the gesture does |
| 9 | Thumbs up, then one finger up | Louder, then it scrolls |
| 10 | One hand at your chin, thumbs up with the other | Louder within about 2 seconds |
| 11 | "Pointer off", then "start pointing" | The head pointer stops, then works again |
| 12 | Close the window | "Camera on" stays, and a message says that the app is still on |
| 13 | "Quit voice control", then "yes" | The app ends, and the camera's light goes off |

## Round 3: Word. On the page Dictation, turn on the panel and the marks

| # | Do this | This should happen |
|---|---|---|
| 14 | Dictate three sentences with a few names | Lines are under the unsure words, also after scrolling |
| 15 | On the panel click a word, "Fix", type another one, Enter | The word changes, has a green line for four seconds, and the cursor is where it was |
| 16 | Dictate one more sentence, "scratch that", then another sentence | Only the last sentence went away, and there is a space before the new one |
| 16b | "Start a numbered list", "laptop", "next item", "charger", "end list" | The bar says "Typed a list in Word" |

## Round 4: the rest

| # | Do this | This should happen |
|---|---|---|
| 17 | Start without `--skip-set-up` and go through set-up by voice | It can be finished without the mouse |
| 18 | General: light and dark, the bar at the top and at the bottom | It changes at once |
| 19 | Close the lid for a minute, open it, say a command | It listens again |
| 20 | Quit the app and start it with `--in-background` in place of `--skip-set-up`, as Windows would | No window opens. A message near the clock says once that it is ready |
| 21 | Use it for 10 minutes for your real work | Write down every time it annoys you |
