# Changes of 17 Dec 2026 (branch `feedback-experiment`)

Two things were worked on today:

- **Morning to 16:41: spoken requests with several steps** ("open YouTube and search for ..."). Plans
  that used to stop after the first step now go on, and any website can be searched. Sections 1-8.
- **17:23 to 18:59: dictation and feedback mode.** Feedback mode logs fewer false corrections, long
  dictation is cut between sentences, and names can be given to the recogniser in advance.
  Sections 9-15.

Each section says what went wrong, what changed, where, and how to try it. Tests at the end of the
day: Understand 1608, Act 554, Voice 337, VoicePc 166 (2 skipped), Python 37, all passing.

Pushed to `abhinav/voice-pipeline`: the merge with Abhinav's main (a91a547) during the day, and
everything after it in the evening.

The voice console has to be restarted to pick up any of this. Quit every console first (type `quit`,
or the bar's X): a running console locks its files, and a new start then runs the old build.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\run.ps1
```

---

## 1. A better language model by default (Block 6b, c5b7812)

**Seen:** Qwen3-4B int4 planned only 32% of the test requests right. It wrote junk where a step ends,
and some answers came back empty.

**Changes:**
- Qwen3-4B int8 is the default when it is downloaded. `scripts\ovms-gpu.ps1 -Model Qwen3` still gives int4.
- `scripts\test-slm.ps1` sends a request straight to the model and shows the plan. `-Repeat N` scores the
  answers against `scripts\slm-test-sentences.txt`.
- Junk after a step is ignored, an empty answer is asked for once more, and server errors are shown.
- A new step, `go_to_website`.

| Model (17 requests, 10 rounds) | Right | Average answer |
| --- | --- | --- |
| int4, before | 32% | not noted |
| int4, with the fixes | 42-43% | about 2.2 s |
| int8 | 82% | about 2.8 s |

**Try:** `powershell -ExecutionPolicy Bypass -File scripts\test-slm.ps1 -File scripts\slm-test-sentences.txt -Repeat 3`

## 2. Merge with Abhinav's main (a91a547)

His ac9c601 is in: screen reading with OCR, formatting from context, list labels and dictation fixes.
- His limits for a spoken yes are used: 0.5 with the talk key, 0.65 hands-free (ours was 0.7).
- Numbers stay as the recogniser wrote them, so two of his tests ("call me at 5", "2 or 3 ideas") now
  expect figures.

## 3. Plans that stopped after the first step (aac5c2c, 72099d4)

**Seen:** "open Chrome and look up the weather" only brought Chrome up, and the bar said done.

**Changes:**
- The first step starts early, while the model is still writing. The rest of the plan was then not
  recognised as the same plan, and was dropped. Now it follows the step already started.
- If the rest still cannot follow, the bar says "Only step 1 ran" in place of done.
- Ctrl+T on a "New Tab" page no longer counts as failed. It looks the same before and after.
- A plan that stops writes a `plan_stop` line to the voice log, without words.

## 4. Search on any website (c29add9, be4a654)

**Seen:** "open YouTube and search for Virat Kohli" read the page before it had loaded, clicked "Search
with your voice", and lost the words.

**Changes:**
- A new step, `search_page`, uses the page's own search box. No website is named in the code.
- A step waits up to 5 s for what it needs to appear on the page.
- On an empty tab, the address bar searches.
- A page without a search box stops the plan, and the bar says so.

After c29add9 int8 got 56 of 63 right (89%) on the longer list of 21 requests. Later in the day, with
sections 5-7 in, it got 40 of 42.

**Try:** "open YouTube and search for Virat Kohli".

## 5. Lists and pages that were not ready (d7f796c, e2d784b, 312ba6e)

**Seen:** "Open Chrome, search for Virat Kohli on YouTube." ran the first part and asked for the rest
again. "Open Chrome and type ..." aimed the typing at VS Code, which was still in front.

**Changes:**
- A spoken list that is not all plain commands goes to the planner as one request.
- The next step waits for the new page or window. If the window never changes, the step is not run
  on the old one.
- A missing app no longer stops a plan that goes to a website next.
- A yes that was heard too unclearly restarts the question, with its full 10 s.

## 6. Clicks on shop pages (3e772f4)

**Seen:** "click Amazon" clicked the middle of the page. Three requests to click a product were
rejected, because its name was only text on the page.

**Changes:** the page itself is never a click target. When the first step is not on screen, the page's
text is read with OCR and the request is planned once more.

## 7. "Open Instagram" without the app (8bce9cf)

**Seen:** with no such app, the assistant asked a question and did nothing. With Outlook in front, it
typed the web address into Outlook.

**Changes:** it now goes to the website. Website steps need a browser in front; otherwise the plan stops
and says "no browser in front".

## 8. How it ran live

The fixes above came from the runs between 10:36 and 15:54. The evening run (from 18:19) had all of them:
between 19:08 and 19:14, 20 requests went to the model and 5 of them were rejected (`slm_invalid`). Why
has not been looked at yet.

---

Feedback mode: the console started with `--feedback`. A panel shows what was dictated, with unsure words
in red or yellow, and logs which words are fixed. The aim is to learn whether the colors point at the
wrong words, and why words go wrong.

## 9. Replaying an old session (5b8f5d8)

`score_script.py --replay-text <session.jsonl>` types the words heard in a session again through Block 7
as it is now. The tester script run of 15 Dec had 19 errors as typed then. It has 11 now, and all 11 are
words heard wrong.

## 10. Corrections that were none (f300f36)

**Seen:** using the address bar, or dictating on while a word was still selected, was logged as a fix.

**Changes:**
- Words in an address bar or search box that has been used are logged as cleared.
- Up to three words said over a selected word are a correction. More than that is not.
- "14th" and "fourteenth" count as the same.

Over the eight sessions up to then, corrected words went from 39 to 21.

## 11. Long dictation is cut between sentences (199b4c5, 4be6619; only with `--feedback`)

**Seen:** a dictation is cut at 20 s at the latest. A cut inside a sentence lost words. In the evening run
it fell inside "canteen", and "Candy" was typed.

**Changes:** the cut moves back to the end of a sentence, and the rest goes into the next dictation. The
first version needed a pause to find it, and steady speech has none. Now the last 10 s are decoded once
more, and the cut goes where the recogniser hears a sentence end. `LengthCut`.

Wrong words in 16 runs of steady computer speech with almost no pauses:

| Where the cut goes | Heera | Ravi |
| --- | --- | --- |
| Not moved (normal mode) | 30 | 47 |
| To a pause (first version) | 56 | 47 |
| To the quietest moment (tried, not kept) | 50 | 54 |
| To a sentence end (now) | 28 | 37 |

With no cut at all there were 35 and 38, so most of what is left does not come from the cut. The text before a
cut appears about 0.5 to 1.5 s later than it did.

## 12. Names told to the recogniser in advance (dbc5610; off by default)

`--feedback --extra-hotwords` adds the names in `hotwords.extra` in `data/understand.yaml` (Rahul, Priya,
Karthik, Bengaluru, ThinkPad and others). `score_script.py --compare a.jsonl b.jsonl` shows which errors
are fixed and which are new.

## 13. The tester script without a microphone (5aa11c7)

`tools\feedback-report\make_script_audio.ps1` speaks the 25 lines with a Windows voice, and
`--replay-audio` takes them through Blocks 2-7. Errors in the 182 words, after section 14:

| Voice | Without extra names | With them | New errors |
| --- | --- | --- | --- |
| Heera | 6 | 3 | 0 |
| Ravi | 8 | 3 | 0 |

Computer voices are clearer than people, so this shows that the names do no harm. How much they help
needs a live run.

## 14. Amounts and times (Block 7, dc6f316; also without `--feedback`)

| Heard | Typed before | Typed now |
| --- | --- | --- |
| 1 lakh 29,990 rupees | 1 lakh ₹29,990 | ₹1,29,990 |
| five lakh twenty rupees | ₹5 lakh | ₹5,00,020 |
| 9.30pm | 9.30pm | 9:30 PM |

Of the 158 different texts in the sessions and test audio so far, only the three this was meant for came out
differently.

## 15. Replacing a word by voice (4be6619; only with `--feedback`)

**Seen:** "Fazahul" was clicked on the panel and "Rahul" said. "Rahul." was typed, with a full stop and an
extra space, and taking the full stop out counted as another fix.

**Changes:** only the word is typed, with the punctuation the old word had. An edit that changes only
punctuation is not counted. `SaidWord`.

**Try:** dictate a sentence, click a word on the panel, and say another word.

---

## Still open

- **Tester script, two live runs:** the 25 lines in `demo/feedback-script-v2.md`, once with `--feedback` and
  once with `--feedback --extra-hotwords`. This decides whether the extra names stay.
- Sections 11 (the second version) and 15 have not been tried with the microphone.
- The 5 requests rejected in the evening run (section 8).
- At 13:08 a plan's question was logged but never seen on the bar. Not explained.
- At 14:58 Chrome was read with only 12 controls, so a page's search box was not found. Not explained.
- A replaced word keeps a capital the old word had ("Candy." becomes "Canteen."), in case it is a name.
- Marks drawn on the words in the app itself (step 7 of the feedback plan) are not started.

## Files

- Data: `data/understand.yaml` (`hotwords.extra`).
- Understand: `Assist/SlmPlanner.cs`, `Assist/SlmTools.cs`, `Assist/SlmEscalation*.cs`, `UnderstandPipeline.cs`,
  `Dictation/Formatting/NumberWords.cs`, `Dictation/Formatting/DictationFormatter.cs`, `Feedback/*`.
- Act: `Execution/Executor.cs`, `Handlers/InputHandlers.cs`.
- Speech: `LengthCut.cs`, `SecondDecode.cs`, `WavBatch.cs`, `VoicePcSpeechSource.cs`.
- Feedback panel: `DocumentTracker.cs`, `FeedbackPanel.cs`, `PanelWindow.cs`, `UiaDocumentText.cs`.
- Voice: `VoiceSession.cs`, `FeedbackLog.cs`, `FeedbackReplay.cs`, `BarFeed.cs`, `Program.cs`.
- Scripts and tools: `scripts/test-slm.ps1`, `scripts/ovms-gpu.ps1`, `tools/feedback-report/*`.
- Contract: the new log fields and args are listed in `CONTRACT-CHANGES.md`.
