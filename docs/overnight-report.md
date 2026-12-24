# Report: the night of 24 December 2026

All four parts and the review are done. Nothing was pushed. The camera was never on, nothing was changed in Windows, and nothing was
downloaded or installed.

## What works now that didn't yesterday

| Part | Now |
|---|---|
| **0. Recordings in the app** | `--play` gives the real app recordings instead of the microphone. 23 of 24 give exactly the same words and decisions as the console; the last is a mumbled one. It found a serious mistake, now fixed: when another program had the log file open, the app stopped listening and still said "Everything's working" |
| **A. Four pages** | Features, Face and hands with "Change gestures", Permissions and Privacy do what they say. So do "Check again", "Save a copy", "Forget everything" and the licences |
| **B. Set-up** | It opens by itself, goes on where you left it, and all pages are real: profile and password, PC check, words, apps, tests, practice. While it is open, nothing you say does anything in another window. Home greets you by name |
| **C. Downloads and a copy that runs elsewhere** | The app can get, pause, check, move and remove its models. A published copy (342 MB) ran from another folder without .NET or this repository: it fetched its 633 MB speech model from a small server on this PC, and listened. "Save a report" makes a zip without words or names |
| **D. Review** | Two readers with fresh eyes found 30 mistakes, and I found a few more; all are fixed. The worst: practice could still click or type in another window |

**Not done, and why**

- Downloads have no address yet, so what is missing says "Coming later". That is your decision (below).
- Longer requests also need the model server program (376 MB). It is not in the list of downloads yet.
- **Nothing really clicked or typed tonight**: every run was with `--no-act`, as you asked. So the first tests below matter most.
- Not checked either, because it needs you or your hardware: the camera, a real voice, sounds, Windows Hello, closing the lid.
- Your app was open all night, and I left it alone. So I could not run the console's parts that need the talk key. All others behave as
  in stage 3. The new `check pc` is tested, but not typed in a running console.

## What you must decide

1. **Where do our own copies of the models live, and may we host them?** Then all download buttons work.
2. **Name, installer and signing.** The published copy is in `logs/overnight/published`. Without models it only says that its speech model
   is missing.
3. **Dictation.** The design says "just talk into a text box". The app needs "dictation mode" first, so set-up now says that. Which one
   do you want?
4. **Signed out it does not listen**, so nobody can sign in by voice. Is that right?

The other choices I made are in [overnight-questions.md](overnight-questions.md), each with what it takes to change it.

## Numbers

| | Before | Now |
|---|---|---|
| Tests | 5,086 | 5,344 pass. Two of them measure time, and pass only when they run alone on this busy PC; that was so before |
| Published copy, on battery | – | window after 3.7 s, listening after 13 s, 1,085 MB memory |

**Long run**, 60 minutes with recordings, a new start every 10 minutes, windows opened and closed: 338 recordings heard. Memory was the same at the end as at
the start (1,164 and 1,166 MB), and at most 1,396 MB in between. No old engine stayed. Handles rose from 1,276 to about 1,380 in the first
40 minutes and then stayed there; about two come from each time the bar is hidden and shown.

The laptop ran on battery from about 2:00, so times are longer than on mains (yesterday: 5 to 6 s until it listens). **It is at 24% now:
please plug it in.**

## What to test by hand, the most important first

Set-up opens at the next start of the app. That is meant to be. Your settings and words are still there.

| # | Do this | This should happen |
|---|---|---|
| 1 | Start the app and go through set-up with your voice. Close it once in the middle and start again | It goes on at the same page |
| 2 | In set-up, on "Open an app", say "open Word" | It says that this opens Word, and nothing opens |
| 3 | Afterwards: hold Right Shift, "open notepad". Then "dictation mode", and dictate a sentence | Notepad opens, and the sentence is typed |
| 4 | Turn on Face and hands, try a smile and a gesture, turn it off | Both work; the camera light goes out |
| 5 | Set-up's camera page: "Test" on the page Face and hands. Cover the camera | "Face found", "Hand found"; then "It can't see anything" |
| 6 | Close the lid for a minute, open it, say a command | It listens again |
| 7 | Sign out, then "Forgot password?" and let Windows confirm you | You can set a new password, and are signed in |
| 8 | "Show numbers", then a number. In our window: "click General" | It clicks that button |
| 9 | Close the bar with ✕. In Notepad say "close this window", then "no" | The bar comes back with the question, and Notepad stays |
| 10 | "Open settings and go to Bluetooth" | Both steps are done |
| 11 | Features: turn Dictation off, then say "dictation mode" | "Dictation is off. You can turn it on in Features." |
| 12 | Change gestures: turn "One finger" off and point | Nothing scrolls |
| 13 | Pause from the icon near the clock, say a command, then "wake up" | Nothing happens; then it listens |
| 14 | Add a name with how it sounds, and dictate it. Give Outlook the name "mail", say "open mail" | The name is right, and Outlook opens |
| 15 | Updates, "Save": open the zip | Nothing in it says who you are |

## How to go back

Each part has its own branch, made from the one before: `git checkout <branch>`.

| Branch | Has | Last commit |
|---|---|---|
| `ui-stage-4` | Everything until last night | bfe3501 |
| `ui-stage-4b` | Parts 0 and A | 934e62f |
| `ui-stage-5` | and part B | 7756b14 |
| `ui-stage-7` | and parts C and D | this one |
