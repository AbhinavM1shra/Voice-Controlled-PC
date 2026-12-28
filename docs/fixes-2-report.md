# Report: fixes after the second hand test, 27 December 2026

Branch `ui-fixes-2`, made from `ui-night-3`. Not pushed or merged. One commit for each point, point 3 has two. **All 6,190 tests are green** (2 skipped as before).

| | Cause | Now |
|---|---|---|
| **1. Longer requests off** | **Not proven.** Still on at 11:03 on 24 Dec; the settings saved at 11:05, while "Set up again" was open, say off. Most likely the card "Longer requests" in set-up: it is chosen already, and one click takes it away. | The bar and the Home page say that they are off and how to turn them on. The bar says when the model is getting ready. The log says when it changes and what changed it. In the code, one place could turn them off without a choice (no result from the PC check); that is fixed. |
| **2. Raise eyebrows** | The head tips back with the eyebrows, past 30 degrees. Any voice in the room blocked it. | The head counts just before the gesture. Only your own moving mouth blocks it. The bar says why a gesture was held back. 30 degrees stays right for a second screen. |
| **3. Typed text** | A slow box takes a later letter for an earlier one. My test window does the same: "hello" became "ooooo". | The app waits until the box shows each letter, and pastes the rest if the box is very slow. Wrong letters are taken away and typed again once. "Scratch that" works after a failure too. **Chrome:** probably another box took over the typing, not proven. |
| **4. Numbers** | Only some ways to say it were known. | "Three", "number three" and "click three" all click. |
| **5. Camera and pointer off** | A near match was enough. | A weak match asks first or does nothing. The bar shows that the camera is off, and says: Say "start pointing". |
| **6. "Click this"** | You went on with the mouse, and that counted as a stop. | What is done stays "done". |
| **7. Endless scrolling** | **Not proven:** the log doesn't show where the hand was. It began 0.7 s after the camera opened. | A hand resting at the face, or there when the camera opens, doesn't scroll. It ends when the page stops moving, or after 12 s. |
| **8. Pointer at the top edge** | Probably the head went past the range from set-up. The first set-up failed because the head turned too little. | The pointer comes back from the edge by itself. If it is stuck, the bar says: say "recenter". That is now also in "What can I say". |
| **9. Same sentence dropped** | **Not proven.** The model took it for a remark, not a request. Why it was done once is not known; a close call, as this report first said, is unlikely (see "Checked on 28 December"). | From 75 to 88% the app asks. The same words within a minute are not dropped again. The number is logged. |
| **10. Search in a website** | The model's plan had no Enter, and no step to open the browser. | The app adds both itself, and uses the page's own search box. |

## What I could not check

- **Nothing was tried with the real camera, your voice, Notepad or Chrome.** Typing was tried for real, in my own window: five kinds of boxes, all right, "scratch that" too. A very slow box where the clipboard can't be used needs about 6 seconds for a short sentence.
- The limits for gestures come from one recording of 18 December.
- Three earlier whole runs, with 3 to 5 test programs at once on a PC in energy saver, had one or two failures each: four different tests that wait only a short time. None is about code changed here. One is fixed; run one after the other, all are green.
- Test kit 0.2.1 doesn't have any of this yet.

## Checked on 28 December (on `abhinav-port`, which has all of this)

- **The real run, with Windows' voices in my own window: 27 tries right.** "Scratch that" and "undo" in all 12 situations, short texts in slow boxes, longer requests off and on. Two more tries ended early because a voice was misheard ("a" for "the"), and nine couldn't start because Windows has lost the files of three voices.
- **The 88%, with the real language model:** it does no harm and hardly ever matters. Of 455 sentences 2 lie between 75 and 88%, and in 156 tries of the whole way it never asked. 95% would be better: it would also ask for "go to the tab on the left" (94%), and no remark that I measured would be asked about.
- **Said again:** four requests that were dropped were done the second time. **But a remark said twice can do something too, without asking** ("my handwriting used to be lovely"). That came with point 9 and is still so.

## Remarks: left as they are (Krish, 28 December)

A remark is something said near the PC that is not meant for it ("the news was awful this morning"). In hands-free the model is asked whether a sentence is one. A "no, not for the PC" from 75 to 88% makes the app ask first, above that it does nothing, and the same words again within a minute are done without that question. This stays so for now. If it gets in the way later, two small changes are ready to make:

1. **A remark said twice asks first**, when the model was sure the first time. Now it can do something at once (`SaidAgain` in `SlmEscalation.Planner.cs`).
2. **95% in place of 88%** (`Drop` in `RemarkCheck.cs`): fewer real requests are ignored, for a few more questions.

Signs that it is time: the app does something while you repeat a sentence to somebody, or a clear request is ignored the first time. The log has `remark check: no at 0.xx` and `remark check: said again, so not asked`.

## Please test again

1. **Longer requests:** turn them off in Features. Do the bar and Home say so? Turn them on and speak at once.
2. **Raise eyebrows** in hands-free, while someone else is talking.
3. **Notepad:** dictate a short text right after opening it, then say "scratch that".
4. **Chrome:** with another app in front, ask for a search inside a website.
5. **"Show numbers"**, then "number three". Then "pointer off" and "camera off".
6. **Pointer and scrolling:** look above the screen and back, then say "recenter". Rest your hand at your face: nothing should scroll.
