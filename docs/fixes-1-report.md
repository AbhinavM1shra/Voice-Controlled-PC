# Fixes after Krish's first hand test

24 Dec 2026, branch `ui-fixes-1` from `ui-stage-6` (21731e5), one commit for each step. Not pushed, not merged. The camera was never on: hands and
faces in the tests are made up. So everything about the camera still needs a real try.

## Why nothing was recorded after 11:04

**Most likely reason, not proven: the camera followed the wrong hand.** It follows one hand and looked for another only when it had lost that
one. For the first 85 of the 155 seconds the hand detector did not run at all: it held on to one hand that did nothing, probably at the chin or on the
keyboard. Whatever the other hand showed was not seen. In the last minute it did look again, and still recorded nothing. That part fits
gestures that are off (two fingers, a double blink): until now they left no trace, neither on the screen nor in the log.

What it was not: no gesture was switched on or off (both `change` lines are the end of "Set up again"), and that measuring had ended.
Not explained: why no sentence was heard after 11:03:26. The old log doesn't say whether hands-free was on. The new one does.

## Fixed

| Step | What is new |
|---|---|
| 1 | While the hand it follows does nothing, the camera looks for another one every 0.6 s. Found on the way: turning face gestures off during "Set up again" blocked the hands for ever. The camera's log now says which gestures are on, and paused, hands-free, practice and measuring. A gesture that the engine doesn't answer is logged, too |
| 2 | The speech model knows the camera's and the pointing words. New: "stop pointing", "start pointing", "use the mouse". "Pointer of" and the like turn it off, while it is on |
| 3 | "Nothing to click here. Say “click here” to click this spot.", below the pointer for 3 s, also without the bar. With the camera, the window is read once more before that |
| 4 | "Two fingers is off. Turn it on in Change gestures.", once per start and gesture. "Change gestures" says that one finger scrolls |
| 5 | "Quit voice control" and the other words ask, and quit after a clear yes or a click. A thumbs up is not enough. Closing the window with the camera on says so every time. The icon's menu turns the camera on and off, and its tip says "camera on" |

**"Click this"** most likely found nothing because nothing was there. On our own 17 pages and in another program, everything that can be clicked was
found. On Home the next button is 92 pixels or more from where Krish pointed. The log doesn't say which window was in front.

**Quitting** was tried in the real app with recordings and `--no-act`: asked, "yes", ended in about a second. The model server (4.7 GB) was gone, and
nothing of ours was left running.

## Different from the brief

- **The speech model does not get the phrases with "on".** With them it heard "pointer on" for "pointer off" in 17 of 112 test sentences. Without them it
  hears "off" as well as before, and "start pointing" better.
- The near matches also count while dictating, as "pointer off" does. While voice control is paused they don't.
- "Thumb and finger" is not told when it is off: it looks too much like one finger.

**Recordings:** of 124, two are heard differently, and none is decided differently. In `51.wav` the last word of a "click on …" is another one, as unsure
as before (0.21). In `A9.wav` there is a space inside a phone number; that is a dictation, and those never get these words.

## Not done or not sure

- The reason in step 1, and the missing sentences, as said above.
- "Pointer off" was tested with the voices of Windows, not with Krish's.
- All 5,896 tests pass (2 are left out, as before). In the full runs three with a time limit missed it once or twice while the PC was busy; alone they pass.

## To try by hand, the most important first

1. Rest one hand at your chin, in view of the camera, and give a **thumbs up with the other**. It should get louder within about two seconds.
2. Say **"pointer off"**, then "start pointing", then "use the mouse".
3. Say **"quit voice control"**, and yes. The camera's light must go off.
4. Close the window while the camera is on. Then turn the camera off in the icon's menu.
5. Blink twice firmly, and point two fingers up for a second. Each should say once that it is off.
6. Say "click this" over an empty place.

If gestures stop again, note the time and keep `logs/vision/`: its `change` lines now say why.
