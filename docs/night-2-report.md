# Report: the evening of 24 December, second night job

Branch `ui-night-2`, made from `ui-fixes-1`. **It is not finished.** The laptop ran on its battery, and at 30% (21:18) I stopped, as the brief says. Part 1 is half done, part 2 about half, parts 3 to 6 are not begun. Nothing was pushed or merged. No camera, no microphone, nothing installed, `VoicePc.*` and `data/commands.yaml` unchanged.

**Not all tests ran.** After the last change these passed: all 715 action tests, 289 tests of the app and 190 of voice control. The whole run (about 5,900) still has to be done.

## Part 1: real clicks and typing

It works for real: in our own window the app typed, clicked, asked and stopped. The fence held both times when I put another window in front: nothing arrived there, and the app ended.

| | What | Tried | Right | What went wrong |
|---|---|---|---|---|
| a | Two sentences | 18 | 17 | "Can you open the window for a minute?" was taken as a request and not typed |
| b | "Scratch that" | 12 | 11 | the same sentence |
| c | "Click Bold" | 12 | 11 | one voice was heard as "click click click click click click Bold" |
| d | A number | 11 | 8 | the second of two buttons with the same name never has a number |
| e | "Click this" | 6 | 6 | |
| f | "Click send" (four answers each) | 6 | 6 | |
| g | "Stop" while typing | 3 | 3 | the last letter came at most 0.1 s after the word |
| h | The panel | 5 | 2 | after "scratch that" the next sentence had no space before it. Fixed, but not yet tried for real |
| i | Marks under words | 5 | 4 | once a word had no line; I don't know why. Scrolling was not really tried: the text was too short |
| j | Clicks on bar and card | 4 | 3 | once the card had closed by itself; I don't know why |

- Only rows a to d were tried ten times. In most of the tries of a and b, and in the first two of h, spaces were not compared.
- Ten more tries are not counted: my test program was wrong there, not the app. In four more of row i no word was unsure, so there was nothing to mark.
- For g, pasting was turned off. Normally text over 40 letters is pasted at once, so there is nothing to stop.
- The voices were Windows' own, not a person's.

## Fixed, each with a test

1. **The panel could change another window.** "Fix" or "Remove" could bring up the window of your last words and type, or press Delete, there. Now it stays where the word is.
2. After "scratch that" the next sentence was glued to the one before ("Friday.Our"). In a box that had been emptied, the next one began with a space.
3. The log of the installed app had the names of what was clicked. Now it has none.
4. Words said at a password box could show on the bar.
5. The bar said "Didn't catch that" over a true message, and nothing at all for a number that isn't there. It said "Say wake up" also when the talk key has to be held. The help offered three phrases that do nothing.
6. Six tests with a time limit. "Stop" was only the test: for real it took 0.1 s.

Without a test of its own yet: when a change on the panel fails, the selection goes back to where the cursor was.

## Found, checked in the code, not fixed

- "Undo" on the bar takes away as many letters as were typed, also when you have typed on or moved the cursor since.
- Long answers on the bar are cut to one line.
- The card to change a word has no "Cancel".

## Reported by the two reviewers, not checked yet

- "Gestures wait while you speak" is true for the face and not for the hands.
- Moving the models to a folder that has another file with the same name can delete the good one.
- With the bar broken for good, only the icon's tip says that the camera is on. Signed out, "wake up" still wakes it.
- "You can get it again at any time" is not true while there is no address for downloads.
- Set-up: "Try again" after a full disk or a wrong file leads back to the same page.
- The smaller ones are in `docs/night-2-findings.md`. Why the memory rises to 1,450 MB is not looked into yet.

## For you to decide

1. In dictation mode, should "Can you open…" be typed? Now it is a request, and the bar offers to type it.
2. Should all buttons with the same name get a number? The language model then gets longer lists, so I left it.

## Next

Plug in the laptop and say "go on": all tests first, then rows e to j up to ten times, the rest of part 2, and parts 3 to 6. The design for part 3 is still in its zip. `docs/test-by-hand.md` is not brought up to date. If you want to try something first, take row 16 there: "scratch that", and then one more sentence.
