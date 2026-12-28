# Report: Abhinav's work of 23 to 28 December, brought in

28 December 2026. Branch `abhinav-port`, made from `ui-fixes-3`; his commit is `9509e96`. Not pushed, `main` not merged. One commit for each part.

| Part | | What is different for our code, and why |
|---|---|---|
| **1. A reply left early** | taken as it is | |
| **2. "Which Delete? There are 5: say a number."** | taken, changed | Ours no longer asked "Delete, or Delete?": since 14 Dec it clicked the nearest one. Now it asks, but only between buttons that can be clicked and stand in different places. "Don't save" in Notepad's box is still one button. |
| **3. Wait until the screen is still; a click that changed nothing** | taken as it is | Our own wait for a page that loads comes after his. |
| **4. Type only into the field that was clicked** | taken, changed | Of several fields with one name, our code finds the right one. A field's name stays out of the app's log, because a chat app names its box after the person. |
| **5. "Pause" and "continue"** | taken, changed | Taking the mouse after the last step pauses nothing (our fix of 27 Dec). The bar says "Your request is paused", because "Paused" alone is what it says when it doesn't listen. |
| **6. A web search in one step** | taken, changed | "Dictation is off" stops it, too. Our bar counts all the steps it does. |
| **7. Prompt reuse** | possible, but no use | Qwen3-4B takes the same settings (`ovms-gpu.ps1 -PromptReuse`), but reuses its prompts without them. So it is off. |
| **8. Settings and contract** | taken | The five switches are on, as in his. |

**Left out:** `act.same_named` with its listing and resolver (ours does that since 25 Dec) and the four of his ten `SameNamedTests` that belong to it: switched off, the nearest one, an exact name first, marks on the picture. Also the repair of an aim that has x and y in one, because only Qwen3.5-4B aims at pictures.

## Two answers

**Would part 4 have caught Chrome's search box (Fixes 2, point 3)?** Yes, if another box took the cursor before the first letter: then the search box gets it back, or nothing is typed. No, if the box was only slow, or was replaced during typing. The log can't tell which it was.

**Web searches, with the real model's plans.** Ours decides where to search, and his sends it in fewer steps, so both stay:

| | Ours (Fixes 2, point 10) | With his as well |
|---|---|---|
| "Search the web for cheap flights to Goa", Chrome in front | Ctrl+L, words, Enter: 3 actions | 1 action |
| "Open Chrome and search for ...", Outlook in front | Chrome, Ctrl+L, words, Enter: 4 actions | 2 actions |
| "Search this site for running shoes" | the page's own box, words, Enter: 3 actions | the same |

Each action less saves a wait and a look at the screen. The words are typed only when the address bar has the cursor.

## Tests

**6,328 passed, 2 skipped as before; it was 6,212.** All were run after each part (7 and 8 together). One row of an old test was replaced: "click send" with a Send in every row now asks. While the PC was busy, tests with short time limits failed in some runs; each of them passed when run again. Our tests also caught one real fault in the new code (a number written the way Windows is set), which is repaired.

## Benches

The planner on saved screens, Qwen3-4B int8, one round of 260 sentences, each on a freshly started server:

| | Before | After | With his prompt reuse on |
|---|---|---|---|
| Right (`planner-bench`, `-fresh`, `-web`) | 222 (140, 68, 14) | 222 (140, 68, 14) | 220 (139, 66, 15) |
| Time for a sentence, middle, in the same order | 0.47, 0.50, 0.67 s | 0.48, 0.47, 0.69 s | 0.49, 0.47, 0.66 s |
| Memory of the server | 4,986 MB | 4,984 MB | 5,602 MB |

**`desktop` and `goals` were not run**, because somebody was using the PC. They click and type for real. With nobody at the PC, and Notepad and Calculator closed, first the server:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\ovms-gpu.ps1
```

Then in a second window, all switches on, and all off. After that the same two with `goals` in place of `desktop`:

```powershell
& "$env:USERPROFILE\.dotnet\dotnet.exe" run -c Release --project src\Assistant.Bench -- desktop --label act-on
```
```powershell
& "$env:USERPROFILE\.dotnet\dotnet.exe" run -c Release --project src\Assistant.Bench -- desktop --label act-off --set act.check_picture=false --set act.wait_until_still=false --set act.check_field=false --set act.one_step_search=false --set act.pause_plans=false
```

**Nothing was tried by voice or with real clicks.** Only the small picture was taken for real: about 50 ms each.

## Taken afterwards: two faults of ours

Krish asked for these on 28 Dec, after the first version of this report. Both repairs are his code, and the new tests fail without them.

1. **Two fields with the same name:** ours went to the one with the keyboard, also when the other one was meant (`ActionTargets.Classify`).
2. **A menu item, or a button such as "Turn on now", that is on the screen twice** was missed by a plan. That was our own fault of 25 Dec (`FirstOfEachName` in two places of `SlmPlanner`). Of two copies it takes the one nearest to the field you are in (else to the middle of the window), as before 25 Dec.

Still worth taking: the aim with x and y in one, on the day we take Qwen3.5-4B. There is nothing else: this is the only commit that his `main` has and we don't.

## Questions for Abhinav

1. Has he run `desktop` and `goals` with the switches on and off since?
2. "Continue" goes on with a paused plan for 10 minutes, also when somebody only dictates that word. Is that long on purpose?
3. On shop pages a picture and its link often have the same name, and "click ..." now asks which one. Does that happen often?
