# Test by hand

For Krish, whenever there is time. Rounds 1 and 2 take about 15 minutes each. Close important documents first: the app really clicks and types.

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
| 4 | "Command mode", "show numbers", then a number | It clicks that button |
| 5 | Put the mouse on a button, say "click this" | It clicks |
| 6 | "Close this window", then "no" | It asks, and Notepad stays open |
| 7 | "Set the volume to 50" | The volume is 50% |

## Round 2: Face and hands is on

| # | Do this | This should happen |
|---|---|---|
| 8 | Page Face and hands, "Set up again" | The head pointer reaches all corners afterwards |
| 9 | Thumbs up, then one finger up | Louder, then it scrolls |
| 10 | One hand at your chin, thumbs up with the other | Louder within about 2 seconds |
| 11 | "Pointer off", then "start pointing" | The head pointer stops, then works again |
| 12 | Close the window | "Camera on" stays, and a message says that the app is still on |
| 13 | "Quit voice control", then "yes" | The app ends, and the camera's light goes off |

## Round 3: Word. On the page Dictation, turn on the panel and the marks

| # | Do this | This should happen |
|---|---|---|
| 14 | Dictate three sentences with a few names | Lines are under the unsure words, also after scrolling |
| 15 | On the panel click a word, "Fix", type another one, Enter | The word changes, and the cursor is where it was |
| 16 | Dictate one more sentence, then "scratch that" | Only the last sentence goes away |

## Round 4: the rest

| # | Do this | This should happen |
|---|---|---|
| 17 | Start without `--skip-set-up` and go through set-up by voice | It can be finished without the mouse |
| 18 | General: light and dark, the bar at the top and at the bottom | It changes at once |
| 19 | Close the lid for a minute, open it, say a command | It listens again |
| 20 | Use it for 10 minutes for your real work | Write down every time it annoys you |
