# Bringing the two branches together

For Krish and Abhinav. Written on 25 December 2026, after a trial merge in a separate folder that is deleted again. Nothing was merged or pushed.

## Where we are

- **There is nothing new in Abhinav's `main`.** Its last commit is still `d4c244d` ("goal lane", 23 December). `voice-pipeline` is at `e300f71`, which is Krish's.
- `d4c244d` has been part of our code since the merge of 23 December (`134ce93`). So taking `main` into `ui-night-2` changes nothing.
- The other way round, `ui-night-2` into `main`, works **without a conflict**, and the result is file for file the same as `ui-night-2`.
- It builds, and all 6,042 tests pass (2 are skipped). They were run on `ui-night-2`, which has the same files.

What Abhinav would get: about 190 commits, about 960 new files and 121 changed ones. Most of it is new projects next to the old ones: the app with its windows, the bar, the engine as a library, the camera and gestures, the installer.

## If Abhinav has work that isn't pushed yet

Then there will be conflicts. In the merge of 23 December these 20 files had one, and both of us still work in them:

| Files | Why | How hard |
|---|---|---|
| `Assistant.slnx`, `README.md`, `CONTRACT-CHANGES.md`, `scripts/ovms-gpu.ps1` | both added lines at the same place | easy: keep both |
| `data/understand.yaml` | new settings side by side, and some defaults | easy, but read each default |
| `Assistant.Act`: `InputHandlers`, `CommandBatchHandlers`, `Interfaces`, `SafetyGate` · `Assistant.Harness/FakeScreenModel` · `VoicePcSpeechSource` | new actions side by side | easy to medium |
| `Assistant.Understand`: `SlmPlanner`, `SlmEscalation.Planner`, `OpenAiCompatibleAssist`, `ILanguageAssist`, `UnderstandPipeline`, and `SlmToolCallTests` | both change how a request is planned | hard: do it together |
| `Assistant.Voice`: `Program`, `VoiceParts`, `VoiceSession` | **13 of its files have moved to `Assistant.Engine`**, `VoiceSession` is much changed | hard: put the change into the new file by hand |

## Which language model

- Abhinav's code asks for **Qwen3.5-4B** first and takes Qwen3-4B when that is all there is. His measurements are with Qwen3.5-4B. Only that one can look at a picture of the window.
- Our app offers **Qwen3-4B** for download, in int8 (about 4 GB) and int4 (about 2.3 GB). It never asks for Qwen3.5-4B.
- **They fit together now**: the same settings file finds whichever is there. With Qwen3-4B, requests that need a picture are not possible.
- We don't know which one plans better with the new short planner. I found no measurement of both on the same sentences.

From Qwen3-4B to Qwen3.5-4B, one step at a time:

1. Abhinav runs `planner-bench`, `planner-fresh` and `planner-web` with Qwen3.5-4B, and Krish with Qwen3-4B int8. Same commit, three rounds each.
2. If Qwen3.5-4B is clearly better: add it to `FeatureList.cs` as a third version, with its sizes and checksums, and to the licence page. It needs model server 2026.4 or newer; 2026.5 is the one here.
3. Measure its memory on a PC with 16 GB and on one with 32 GB, and set what the app asks for from that.
4. Decide about pictures of the window. The Privacy page must say so before the app may use them.
5. Make it the default for new installs. Whoever has Qwen3-4B keeps it until they choose the other one.

## One fault to know about before the merge

In `main`, too, a number (or "click delete") can press **another button with the same name**: the first one in the window, and not the one with the number. It is fixed in `ui-night-2` (commit 67fa3df, and the one after it for `Executor.cs`). Whoever uses `main` before the merge should take these changes over first. "Scratch that" and "undo" there can also delete text that was typed by hand; that is fixed in `ui-night-3`.

## What we have to decide together, in this order

1. **Does Abhinav have work that isn't pushed?** If so, push it to a branch of its own first, so that nothing is lost.
2. **Is the contract all right?** We added actions, sources and log messages (`CONTRACT-CHANGES.md`, from 15 December on). Nothing was taken away or renamed.
3. **Are two changes in Abhinav's own files all right?** `new_tab` in `data/commands.yaml`, and two decodes at the same time in `SherpaOfflineRecognizer.cs`.
4. **Is moving the files to `Assistant.Engine` all right?** After that, nobody should change the old places any more.
5. **Which language model** (see above). This doesn't have to wait for the merge, nor the merge for this.
6. **How does it go into `main`?** I suggest one pull request from `ui-night-2`, read project by project, and no other work in `Assistant.Voice` and `Assistant.Engine` until it is in.
