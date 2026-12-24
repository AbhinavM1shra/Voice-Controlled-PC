# Brief for Claude Code: fixes after Krish's first hand test

Written 24 Dec 2026, and brought up to date the same day after stage 6. Krish used the app with his own voice and camera from 10:53 to 11:07;
that was `ui-stage-7` at 455f34e5, before stages 7b and 6. Work on a new branch **`ui-fixes-1`**, made from `ui-stage-6` (21731e53).
One commit for each step, with tests.

Stage 6 has changed the bar, and some of this may be better or in another place by now. Look at today's code first, and use what is there:
`Assistant.Bar` with its messages, "Camera on" and the outlines. Build nothing twice.

## Rules

- Never push, merge, or change `main`, `vision-lane`, `VoicePc.*` or `external/`. What you need from there goes in
  `docs/requests-for-voicepc.md`.
- Run the app only with `--no-act` and a `--user-folder` under `logs/ui-fixes-1/`. Never touch `%LOCALAPPDATA%\VoiceAccess`.
- Do not turn on the camera. Use recorded streams, stand-ins and unit tests.
- Install nothing, and never run Setup.exe: this is a laptop of the company.
- No spoken words in any log or in git. No downloads, no new packages.
- **Do not change `data/commands.yaml`.** The training data for Abhinav's language model is built from it.
- Stop only programs that you started. If something is unclear, choose what is easiest to undo, and say so at the end.

## What happened (from the logs)

Look at `logs/voice-log.jsonl`, `logs/act-log.jsonl` and `logs/vision/`, sessions `20261224-105440-6601`, `-110312-3493` and `-110443-601c`.

| Time | What | Result |
|---|---|---|
| 10:58:07 to 10:58:30 | "click this", 6 times, head pointer at about 1600,740 | `nothing_named`, no candidates at all. Krish thought that nobody was listening |
| 11:01:11 to 11:01:35 | Krish was asked to say "pointer off". 6 sentences of 2 words, 10 or 12 characters | No command matched. 4 went to the language model, which said that they were no command |
| all the time | Blink twice, two fingers | Nothing, and no message. They are off at first (`GestureNames.AtFirst`) |
| 11:04:47 to 11:07:22 | Camera on, a face and a hand seen in every 5 seconds | Not one `vision.gesture` line, fired or suppressed. No sentence in the voice log after 11:03:26 |
| about 11:06 | Krish closed the window | The camera and the head pointer stayed on, and he did not know why |
| 11:07:22 | Last line of the last session | There is no `end` line, so it was probably ended by force |

## Step 1: why nothing was recorded after 11:04

Find the reason before you change anything. Things to check first:

- Two `change` lines at 11:04:56 and 11:05:08 come just before the silence. Are they gestures that were switched on in "Change gestures"?
  Does `SetGestures` leave the face, blink or hand part stopped, reset, or waiting?
- Was the engine paused, signed out (`_pausedAtTheDoor`), in practice, or with hands-free off after the restart at 11:04:43?
- Can calibration that was started with "Set up again" and never finished block all gestures, without a word on the screen?

Fix what you find, with a test that switches gestures on and off while a recorded stream plays. If you can't find it, say so, and log
what is missing (paused, hands-free, calibrating, which gestures are on), so that the next test shows it.

## Step 2: "pointer off" and the other camera words

These phrases never go to the language model. That is by design, and stays so. The mistake is earlier, in hearing:
`Block4Phrases.For` only gives the speech model the phrases of `commands.yaml`, not those of `gestures.yaml`.

1. Give the speech model the phrases of `gestures.yaml` too (`voice_commands` and the pointing phrases), when gestures or
   pointing are on. Not while dictating.
2. Add easier phrases: "stop pointing" and "start pointing", and "use the mouse" for pointer off.
3. Near matches, in a list of their own in `gestures.yaml`, such as "pointer of", "point off" and "pointed off". Use them only when the
   whole sentence is that phrase, no command matches, and the thing is on now. **Only for turning something off** (pointer, camera,
   gestures, dwell). Turning the camera on always needs the exact words.
4. All this happens before the language model is asked.

Check with the existing recordings that no other sentence is heard or decided differently. List every difference.

## Step 3: "click this" finds nothing

1. Find out whether it should have found something. The front window had 55 controls, read in 7 to 11 ms, so it may have been our own
   window (`OwnWindowReader`). Test "click this" with the head as pointer on our own window and on another one. Suspects:
   `LiveControls.IsVisible` for our own window, and controls that are not read again after the window changes.
2. When nothing is found, say it where the user looks: on the bar, and in the small message of the gestures (`GestureMessage`) near the pointer for
   about 3 seconds, also when the bar is hidden. Words: "Nothing to click here. Say “click here” to click this spot."

## Step 4: say when a gesture is off

When the camera sees a gesture that is switched off (two fingers, four fingers, the other hand signs, a double blink), say once per start and
gesture, in the same small message: "Two fingers is off. Turn it on in Change gestures." It still does nothing, and must not make another gesture wait. A double
blink counts only when it is clear, because people blink. In Two fingers' line on "Change gestures", say that scrolling is one finger.

## Step 5: closing and quitting

1. **By voice.** "Close voice control", "quit voice control", "exit voice control", "close the assistant", "close assistant app" and "quit the
   assistant", said alone, ask: "Quit Voice control? The microphone and camera go off." After a yes it does exactly what Quit in the
   icon's menu does. Always ask, at any confidence. It must work with any window in front. Handle it in the engine like "open voice
   control" (`HostWindow`, `OpenAsked`), not in `commands.yaml`. In the console the same words only say how to quit.
2. **Closing the window while the camera is on** says every time, not only the first: "Voice control is still on, and so is the camera. Quit
   it from its icon near the clock." With the camera off it stays as it is now. The sign "Camera on" from stage 6 stays there, too.
3. **The icon's menu** gets, if stage 6 has not done it, "Turn the camera off" while the camera is on, and "Turn the camera on" while Face and hands is on and the camera
   is off. The icon's tip says "camera on" when it is.
4. After Quit the camera is off, the model server is gone, and the logs have their last line. Test that nothing of ours is left running.

## The end

All tests green. Then write in `docs/fixes-1-report.md`, on one page: what the reason in step 1 was, what is fixed, what is not, and a short
list of what Krish should try by hand, the most important first. Stop there.
