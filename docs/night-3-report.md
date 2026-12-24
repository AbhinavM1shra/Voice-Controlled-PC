# Report: the third night job, 25 December 2026

Branch `ui-night-3`, made from `ui-night-2`. Not pushed or merged. **All 6,079 tests are green** (2 skipped as before).

## 1. "Scratch that" and "undo"

They delete only when exactly the app's last words stand right before the cursor, in the same box. Otherwise nothing happens, and the bar says why. The same goes for "Undo" on the bar and "make that a command".

**For real, in my own window: all 10 situations right** (typed on by hand, cursor moved, another box). One needed a second try, because the app wasn't sure what it had heard and asked first.

What is different now:
- **"Undo" is much stricter.** Ctrl+Z often took your own typing along. In a text it now takes back only the last thing the app did there: its words, a new line, a cut or a paste. Not bold, and not two steps in a row.
- **Where a box can't be read, both do nothing**, perhaps in Google Docs. I couldn't try real apps: please do 3b and 3c in `docs/test-by-hand.md`.
- Test kit 0.2.1 doesn't have this yet.

## 2. The language model (`docs/model-results.md`, with the commands for Abhinav)

| | Right answers | New sentence | Memory |
|---|---|---|---|
| Qwen3-4B int8 (in use) | 664 of 780 (85%) | 0.49 s | 5.0 GB |
| Qwen3-4B int4 | 518 of 780 (66%) | 0.55 s | 3.2 GB |

Abhinav needs the commit for this, so it has to be pushed first. The server is stopped.

## For you to decide

1. **Is the strict "undo" right?** Looser would be: press Ctrl+Z, look what is gone, and bring it back if it was yours.
2. **Should the app go on offering int4 for PCs with 16 GB?** One answer in three is wrong. I suggest saying so at the download.
