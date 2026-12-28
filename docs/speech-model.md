# The speech model: Parakeet Unified, since 28 December 2026

Krish decided: accuracy first, for now. `speech.model` in `data/understand.yaml` says which model is used. Back to the one before: `model: parakeet-tdt-0.6b-v2-int8`. For one run in the console: `--speech-model <name>`.

## What was measured

Krish's 74 recordings of 14 December, against the lines he read aloud: 71 commands in 51 recordings, and 11 sentences of dictation. The recordings, the right text and the test are in `recordings/stt-test/` (not in git).

| Model, on its own | Commands right | Time for a recording, middle |
|---|---|---|
| Parakeet Unified English 0.6B int8 | 64 of 71 | 0.65 s |
| Parakeet TDT 0.6B v2 int8 (before) | 56 of 71 | 0.20 s |
| Parakeet Ultra int8 | 53 of 71 | 0.20 s |
| Whisper large-v3-turbo int8, on the GPU | 41 of 71 | 0.37 s |

| In the app's own listening pipeline | Unified | v2 |
|---|---|---|
| Commands right | 63 of 71 | 57 of 71 |
| Recordings all right and at 0.60 or more | 35 of 51 | 26 of 51 |
| From the end of speech to the text, middle (18 short commands at normal speed) | 0.89 to 0.91 s | 0.47 s |

Other hint word strengths, more silence and a wider search gave 51 to 65, so the usual settings stay. Dictation is about as good as before.

It is one recording, of one person, made with Sound Recorder and not through the app's microphone.

## What it needs

- **Silence after the speech.** Without it, it drops the end of the last word ("Turn the volume"). Half a second is added before each decode (`ModelSpec.SilenceAfter`).
- **"Yeah" is no answer.** Of 140 sounds such as "uh", "eh" and "ah" it made a confident "Yeah." of 9 (the v2 of 3), and never a "Yes.". So a lone "yeah" confirms nothing: the bar asks for "yes" or "no". With no question open, in command mode, it is left alone (`"ignored": "yeah_may_be_noise"` in the log). In hands-free dictation it isn't typed either; with the talk key held it is.
- **Real noise is stopped earlier.** Of 240 made-up noises (typing, knocks, hum, breath) the speech detector let 3 through, and Unified made no words of them.

## What was still lost, and why (the same evening)

Of the commands that failed, four were heard right or nearly so, and thrown away by our own rules:

| Heard | Confidence | Before | Now |
|---|---|---|---|
| Open Claude | 0.21 | thrown away | asks |
| Make that bold | 0.14 | thrown away | asks |
| Press Ctrl S | 0.38 | thrown away | asks |
| Paste tag | 0.63 | not a command | asks "Did you mean paste that?" |

"Open the downloads folder" is heard right since the user's folders are hint words. With 226 everyday sentences at three confidences each, 8 are asked about, 4 before, and nothing more runs by itself.

Still wrong: "press alt F4" ("Press all a fool"; say "close window"), and names that are on no list, such as "Resume Proofs" when it is not on the screen.

## When it is not there

The v2 is used, and the console says so in its first lines. The voice log has the model of each sentence. `scripts\get-models.ps1` gets both; `-NoUnified` leaves this one out (663 MB). Set-up in the app and the test kit only bring the v2.

Its licence is the NVIDIA Open Model License, not CC BY 4.0: to be read before the app is given to others with this model in it.
