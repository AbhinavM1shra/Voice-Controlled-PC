# Changes of 23 Dec 2026 (branch `vision-lane`, pushed as `voice-pipeline`)

## 1. `main` merged into the vision lane, nothing dropped from either side

**What came together:** `abhinav/main` at d4c244d (10 commits, 19-23 Dec) and `vision-lane` at 041b87b. They had
been apart since ac9c601. 20 files conflicted.

| From `main` | From `vision-lane` |
| --- | --- |
| short planner (`slm.planner: v2`, the default), goal lane, recipes, chat | head pointer, face and hand gestures |
| the bench (`src/Assistant.Bench`), vision on demand | feedback mode, hotword recheck, plan scoring |
| dictation history, own vocabulary, modes per app, paste, stop phrase | `go_to_website` and `search_page` |
| takeover watch, quiet other sound, listening options | prompt cache log, plan test (`scripts/test-slm.ps1`) |

**Where both sides had changed the same thing:**
- **A spoken list with a question in it:** both had written "hold the rest until the yes". One held list now, used by
  the spoken yes, the gesture yes and the button.
- **The model server script:** Qwen3.5-4B when it is downloaded, else Qwen3-4B int8, else int4. Models are looked for
  in `models\` first, then in `%USERPROFILE%\ovms-models`. The metrics page is on for each of them.
- **The prompt cache log** counts the short planner's and chat's requests too.
- **The plan test** (`:plan`, `scripts/test-slm.ps1`) sent the first planner's words with the short planner's page. It
  now asks as the app does, with either planner.
- **A website or a page search inside a goal** waits for the address bar or the search box, as in any other plan.
- **YamlDotNet** is 18.1.2 everywhere: 16.3.0 has a known security problem (NU1903) that stopped the build.

**A bug only the two together had:** with `--feedback`, dictation history stopped with an error on the `would_drop`
mark. History now reads only the text.

**Tests brought in line:** three on `main` still expected 8 steps and 6 s where `understand.yaml` says 10 steps and
10 s. A few of ours expected messages without the new ending "Should I think more about it? Say yes."

**How it was checked that nothing is missing:** every test name of both sides is in the result, apart from three that
were renamed on purpose earlier. Every line that either side added was looked for in the result; the 114 and 83 that
are not there word for word were read one by one, and each is in the joined code.

## 2. The short planner can go to websites and search them

**The problem:** the short planner is the default, and its page had no step for a website. `go_to_website` and
`search_page` could not be reached. "Go to youtube" did nothing; "open the bbc website" looked for an app of that name.

**The change** (a commit of its own, so it can be taken back alone):
- Two steps on the planner's page: `site NAME` and `search WORDS`, with 11 examples in `data/short-examples.yaml`.
  They become the same `go_to_website` and `search_page` as before, with the same checks: only a site and words that
  were said, only with a browser's address bar in front, no ending added.
- The remark check gets one request and one remark about websites. It was sure that "go to youtube" asks for nothing.
- A stray sign that Qwen3-4B int8 writes where its answer should end ("ctrl+v" and an odd letter) is left out after a
  key, a style or a number. The person's own words keep every sign.
- After an app that is not installed, the model is told that the site step may be what is meant.

**Measured** with Qwen3-4B int8 on the Arc GPU, at temperature 0. The same build differs by up to 7 of 64 between runs, so only the website
row is a real change:

| Set | Before | After |
| --- | --- | --- |
| Websites (`data/planner-web.yaml`, new, 18) | 3 | 14 |
| Planner bench (`data/planner-bench.yaml`, 160) | 135 | 138 |
| Second set, three runs each (`data/planner-bench-new2.yaml`, 64) | 41, 37, 44 | 37, 44, 44 |
| Remark check on all 776 bench sentences: requests stopped | 23 | 13 |
| Remark check: remarks let through | 87 | 88 |

Time for an answer is the same: median 559 ms before, 551 ms after.

**Still wrong:**
- "The amazon website was down all morning" goes to Amazon. Before, it cleared the desktop.
- "I searched for my keys for an hour" becomes a goal with a note in Notepad. The app asks before it does that.
- "Open flipkart and search for running shoes" first tries an app called Flipkart. When there is none, the model is
  asked again and told of the site step.
- "Look up the weather in bangalore" goes to a weather site and types the town, without a search.

**Not measured:** Qwen3.5-4B, the model `main` was tuned with, is not on this PC.

## 3. Head pointer: steadiness 0.6

`steadiness` of the head pointer in `data/understand.yaml` is 0.6 (was 0.5): a little steadier at rest.

## Tests

Act 657, Understand 2479, Vision 389, Voice 410, VoicePc 192 (2 skipped), all passing. New: `ShortWebsiteTests`.

Not run: the `desktop` and `goals` benches, which work the real desktop. Not tried live: the merged app with a
microphone and camera.
