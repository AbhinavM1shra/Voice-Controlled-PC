# Report: the third night job, 25 December 2026

Branch `ui-night-3`, made from `ui-night-2`. Nothing was pushed, merged, installed or downloaded. No camera, no microphone, Setup.exe not run, `VoicePc.*` and `data/commands.yaml` unchanged. **All 6,079 tests are green**, 2 are skipped as before.

## 1. "Scratch that" and "undo" delete only the app's own text

Before deleting, the app looks whether exactly its last words stand right before the cursor, in the same box. It selects them, looks again, and presses Backspace once. Otherwise nothing is deleted, the cursor stays, and the bar says why: "Nothing was deleted. My last words aren’t right before the cursor any more". When you put the cursor back, "scratch that" works again. The same goes for the button "Undo" on the bar and for "make that a command".

**For real, in my own window: all 10 situations right.** Typed on by hand, typed and taken away again, cursor moved, cursor at the beginning, another box, with "scratch that", "undo" and the button. One needed a second try: the app wasn’t sure what it had heard, and asked first. "Undo" after "scratch that" and "redo" after "undo" also work.

**What is different now:**
- **"Undo" is much stricter.** It used to press Ctrl+Z, and that often takes your own typing along. In a text it now takes back only the last thing the app itself did there: its words, a new line, a cut or a paste. Not bold, and not two steps in a row.
- **Where a box can’t be read, both do nothing.** That may be so in Google Docs, for example. I couldn’t try real apps: please do 3b and 3c in `docs/test-by-hand.md`.
- Also fixed: two spaces before a dictation when you had typed by hand in between.
- Test kit 0.2.1 doesn't have any of this yet.

## 2. The language model: `docs/model-results.md`

| | Right answers | New sentence | Memory |
|---|---|---|---|
| Qwen3-4B int8 (in use) | 664 of 780 (85%) | 0.49 s | 5.0 GB |
| Qwen3-4B int4 | 518 of 780 (66%) | 0.55 s | 3.2 GB |

The page has the exact commands for Abhinav. The commit has to be pushed first. The server is stopped.

## For you to decide

1. **Is the strict "undo" right for you?** I took your words literally. Looser would be: press Ctrl+Z, look what is gone, and bring it back if it was yours.
2. **Should the app go on offering int4 for PCs with 16 GB?** One answer in three is wrong, and it often plans the same sentence differently the next time. I suggest saying that at the download.
