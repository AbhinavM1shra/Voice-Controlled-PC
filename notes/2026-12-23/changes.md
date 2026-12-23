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

## 3. Head pointer: steadiness 0.7

`steadiness` of the head pointer in `data/understand.yaml` is 0.7 (was 0.5, then 0.6): steadier at rest.

## 4. NPU test: speech and the language model stay where they are

A proposal was to run the speech recogniser's encoder on the NPU, and then to move everything there. Measured on this
PC (Core Ultra 7 258V, plugged in) with a trial recogniser that uses the same features, search and hotwords as today's.
**Nothing in the app was changed.** The gesture models already run on the NPU and stay there.

**Speech (Parakeet), time for one decode with 553 hotwords:**

| | CPU, today | NPU trial (OpenVINO 2025.4, as the gestures use) |
| --- | --- | --- |
| Up to 2 s of speech, after a 3 s pause | 145 ms | 266 ms (encoder 120, search 143) |
| 2-8 s, after a 3 s pause | 197 ms | 437 ms (encoder 242, search 185) |
| Up to 2 s, four busy processor threads | 152 ms | 251 ms |
| Memory of the test program, one path loaded / both | 0.7 GB | 3.7 GB |
| Longest gesture frame while speech is decoded (normally 17 ms) | 21 ms | 64 ms |

- OpenVINO 2026.5 runs the encoder faster: 95 ms for 2 s and 221 ms for 8 s, after a pause. With a quicker search that
  could at best save a few hundredths of a second on short commands, and longer speech would still be slower.
- The encoder takes the same time for a 4 s length as for 8 s, so a 4 s length is no use.
- Words: on the 50 script clips the CPU made 51 errors in 364 words, the NPU 53. On 73 real recordings the words were the
  same in 60. On 11 checks of those, the confidence fell on the other side of 0.60 or 0.85, so the app would have
  asked where it runs today, or the reverse.
- Not measured: on battery, where the CPU is slower.

**Language model (Qwen3-4B), the app's own requests:**

| | GPU int8, today | NPU int4 |
| --- | --- | --- |
| Time for an answer | 0.83 s on average | 4.5 s (median of 14) |

The int4 model on this PC gives junk on the NPU even for a plain question, so its accuracy could not be judged. The time
goes on reading the request (about 2000 tokens), which the server does afresh each time on the NPU. The app gives up
after 4 s (`slm.tool_timeout_ms`).

**What does slow real commands down:** a command heard below 0.85 is decoded a second time without hotwords
(`HotwordRecheck`). In the voice log since 17 Dec, short commands ending at 0.85 or more took 147 ms (221 of them), and
those below it 293 ms (472). Changed in section 5.

## 5. Unsure short commands: both decodes at the same time

A short command heard below 0.85 with the hint words is also decoded without them. The second decode used to start
after the first. For clips up to 3 s of audio both now start together. The rules for using the second one are the same.

- A sure command is given back at once. Its second decode finishes in the background and is not used.
- If that one is still running when the next command comes, the next one is decoded the old way, so there are never
  more than two decodes at once.
- Both use the one loaded model.
- Switch: `speech.recheck_side_by_side` in `data/understand.yaml` (new section, `true`). `false` is the old way.
- `SherpaOfflineRecognizer` (speech project) ran one decode at a time. It has a new option `MaxParallel`; the default is
  still 1, and the app sets 2 when the switch is on.

**Measured (plugged in, 553 hint words), median and slowest tenth:**

| | One after the other | Side by side |
| --- | --- | --- |
| Unsure, up to 2 s (31 clips) | 271 ms (347) | 154 ms (202) |
| Unsure, 2-3 s (5 clips) | 440 ms (596) | 279 ms (317) |
| Sure, up to 3 s (24 clips) | 170 ms (246) | 178 ms (304) |
| End of speech to text, 11 clips replayed through the listening part of the app, 9 of them unsure | 491 ms (longest 771) | 352 ms (longest 423) |

Words and confidences were the same on all 74 clips.

**Cost:** every short clip now takes two decodes, so more processor time, also for the third of short commands that did
not need it. Not measured: on battery, and live with a microphone.

## Tests

Act 657, Understand 2480, Vision 389, Voice 416, VoicePc 193 (2 skipped), all passing. New: `ShortWebsiteTests`, and
tests for the side-by-side decodes, one of them on the real speech model.

Not run: the `desktop` and `goals` benches, which work the real desktop. Not tried live: the merged app with a
microphone and camera.
