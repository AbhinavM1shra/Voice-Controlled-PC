# Brief for Claude Code: fixes after Krish's second hand test

Written 27 Dec 2026, from `ui-night-3` at 22183569. Krish used the app with his own voice and camera from 15:08 to 17:13.
Work on a new branch **`ui-fixes-2`**, made from `ui-night-3`. For each point: find the cause, fix it with a test, one commit each.
If the logs can't prove the cause, say so.

Logs: `logs/voice-log.jsonl`, `logs/act-log.jsonl`, `logs/vision/20261227-150813-4818.jsonl`, `-152020-48c4.jsonl`, `-164608-893b.jsonl`.

## Rules

- Never push or merge. Don't change `main`, `VoicePc.*`, `external/` or **`data/commands.yaml`**.
- No camera and no microphone. Run the app only with `--no-act` and its own `--user-folder`, except in your own test window.
- Install nothing, never run Setup.exe, no model downloads, no new packages. No changes to Windows settings.
- Never write to `%LOCALAPPDATA%\VoiceAccess`. No spoken words in logs or in git.
- Stop only programs that you started.

## 1. Longer requests were off, and nobody noticed (most important)

In all three sessions, until 17:03:27, `slm.not_asked` says "6b is off (:slm off)". The language model was not asked once. Before that it last
answered for a spoken phrase on 24 Dec at 17:55. The default in `VoiceSettings` is on. Krish turned it on between 17:03:27 and 17:03:50,
and from 17:04:24 it answered. So the model itself works.

Of the phrases heard clearly (confidence 0.60 or more, command mode), the commands matched 50% today. On 14, 16, 17 and 21 Dec it was 29 to 54%,
and the language model added 20 to 42% on top. So the commands are not worse. The second half is missing.

- Find everything that can turn the switch off without the user choosing it. Look at `RealSetUp.RememberWishes`, `ChooseRecommended`,
  `WithoutSpaceAsync`, a PC check that has not finished (`_pc` is null), `--skip-set-up`, and reading an older settings file.
  It was already off at 15:08:37, before "Set up again" at 15:09:48.
- Write to the log when the switch changes, and what changed it.
- When a clear phrase is not understood and longer requests are off, the bar says so in plain words, and how to turn them on.
- The Home page shows that they are off.
- While the model loads (about 30 seconds) the bar says that it is getting ready. At 17:03:50 and 17:03:57 two sentences were lost
  ("the model is not running").
- All your spoken tests since 24 Dec 20:30 ran with the model off. Add a test of the whole way with it on (a stand-in model is fine).

## 2. Raise eyebrows never clicked

Five tries: 15:09:34 `face_turned_away`, 15:11:12 `not_calibrated`, 15:11:22 `speaking`, 16:47:31 `user_input`, 16:56:09 `face_turned_away`.
In hands-free, other people talking must not block it all the time. Is the limit of 30 degrees right when he looks at a second screen?
When a gesture is held back, the bar says why, in plain words.

## 3. Typed text that "is not there"

15:20:57 failed with `not_changed`, then "scratch that" had nothing to delete. At 16:50:11 dictation and "scratch that" both worked.
**The same happened twice in Chrome**, at 17:04:44 and 17:05:13, in the search box of a web page (plan step `search_page`): `focus` was done,
then `type_text` failed with `not_changed`, and the plan stopped, so Enter was never pressed. Typing into the address bar passed four times.
**In Notepad the text probably lands, but with wrong letters.** 17:13:03 and 17:13:16 failed the same way, and Krish sent what seems to be the text in
Notepad: a word of five letters came out as its last letter five times, and another part had one letter four times. Then the check was right. The comment on
`Type` in `Win32WindowManager.cs` describes this: a slow app takes a later character for an earlier one, and the pause after each character
should prevent it. Before today 236 of 245 texts typed into Notepad passed the check. Today it was 0 of 3, the last two
with the language model loaded and Notepad opened a few seconds before.

- Repeat it with a text box in your own test window that handles its keys slowly.
- Make short texts arrive right in a slow app. Look at pasting them as the long ones are (`paste_over_chars` is 40), with the user's clipboard
  put back, or at waiting until the box shows what was typed. Don't only make the pause longer.
- When the check finds wrong letters, take away exactly what was typed and type it again once. If it can't tell what is its own text, it changes nothing
  and the bar says so.
- "Scratch that" must also work after such a failure, as safely as now.
- Then look at Chrome: is it the same cause, or another box?

## 4. Numbers

15:21:29: after "show numbers" the next words were not understood. At 17:12:38 one word, probably the bare number, clicked the right way.
While numbers are shown, accept "three", "number three" and "click three".
Do it in code, not in `commands.yaml`.

## 5. "Camera off" and "pointer off" heard by a near match

- 16:49:17: a near match for "camera off" with confidence 0.36 turned the camera off. It stayed off until 16:55:58, so there were no gestures
  and no head pointer for more than six minutes. Below a sensible confidence it must ask first. The bar must show that the camera is off.
- 15:14:23 to 15:14:29: probably "pointer on" misheard while pointing was off. Don't turn it on by a guess. The bar says: Say "start pointing".

## 6. "Click this" in the app's own window

16:47:35 and 16:47:39 are logged as "cancelled by stop", although set-up opened. The result and the bar must be true.

## 7. Scrolling without end

15:08:34 to 15:08:54: 199 scroll steps up while the pointer did not move. A resting hand must not scroll. Also stop when the page no longer moves.

## 8. Head pointer at the top edge

It was stuck at y = 0 at 16:46:45 and 16:46:49, and the first head set-up failed at 15:10:42. Look for the cause, and make "recenter" easy to find.

## 9. The same sentence, once done and twice ignored

17:05:36, 17:05:42 and 17:05:47: three phrases of six words and 23 characters, probably the same one, heard at 0.95 or more. The second one
scrolled. The other two were dropped as "short planner: a remark, so no steps". Find out why, and ask in place of dropping when it is a close call.

## 10. Searching inside a website

- 17:11:43: a sentence with a search was planned as `press_keys` and `type_text`, without Enter, so nothing was searched. Krish had to finish it himself.
- 17:11:07: a sentence for Chrome with another app in front began with a new tab in that other app. It stopped safely ("no new tab or window
  appeared"), but it should have gone to Chrome first. The second try did, at 17:11:28.

## At the end

All tests green. Write `docs/fixes-2-report.md` on one page, with at most 6 things for Krish to test again, and stop.
