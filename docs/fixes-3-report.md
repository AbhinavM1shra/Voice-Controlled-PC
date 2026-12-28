# Report: four small fixes, 28 December 2026

Branch `ui-fixes-3`, made from `ui-fixes-2`. Not pushed or merged. One commit for each point, and one that repairs three tests. **All tests are green:** 6,201 passed, 2 skipped as before.

| | Before | Now |
|---|---|---|
| **1. Bar** | A sound without words left "Working on it / One moment" there for up to 6 seconds. | The bar goes back at once. The same for voices it ignores, for words heard while an answer is read aloud, and for a "yes" to a question that has just run out. If something said before is still being worked out, "Working on it" stays until that is done. |
| **2. Set-up, privacy** | "So it makes the same mistake less often" | "Learns a name after you correct it the same way twice" |
| **3. Set-up, the list** | Taking the tick away deleted the list. | It asks "Stop keeping this list?" first, as the page Activity does. After "Cancel" the tick is back. |
| **4. Hidden bar** | Only the icon's menu could show it again, and nothing said that it had failed. | General has the switch "Show the bar" above "Bar position". Home says "The bar is hidden" or "The bar has stopped working", with the button "Show the bar". |

`VoicePc.*` is unchanged.

## How it was checked

- **Point 1:** the old and the new app heard the same recordings (`--no-act`, own user folder, out of sight). After each of the three sounds it ignores, the old bar said "Working on it"; the new one went on saying "Listening".
- **Point 4:** in the same way with the switch, Home and its button. The setting is saved each time.
- **Points 2 and 3, and a bar that fails:** only in tests, with the real windows.

## Good to know

- **Reading aloud was not tried live.** The app has no switch for it; only the console has (`--speak`).
- **A hidden bar still comes back by itself** to ask or warn, as before. The switch then goes back on, too. Its small text says that it comes back.
- **Two more texts were put right afterwards.** When the bar has failed, the top of Home says "Voice control works, but the bar doesn't" and no longer "Everything's working". The page Privacy says "Learns a name after you correct it the same way twice" under "Words you correct", as set-up does.
- With several test programs at once, a test with a short time limit can still fail now and then (`A_slow_model_times_out…`, `Words_that_are_in_use…`). Both are green in a run with less going on.
