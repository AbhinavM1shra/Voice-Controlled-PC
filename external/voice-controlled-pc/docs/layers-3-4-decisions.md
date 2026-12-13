# Layers 3–4: decisions, and what comparable systems do

Built 6 Dec 2026 against the architecture doc (Layer 3 · Speech recognition, Layer 4 · Mode manager
and router), on top of the Layers 1–2 that were tested on the laptop on 5 Dec. Each choice the doc
left open, or that implementation forced, was checked against what similar tools publish before it
was made. Values marked *doc* come straight from the architecture document.

> **7 Dec: Spelling mode is shelved.** Nothing enters it any more — not the phrases ("spelling mode",
> "spell that", …), not `--mode spelling` (refused), not vpc-listen's M key. The grammar leaves out its
> phrases, so they are neither recognised nor used as hotwords nor listed in help. The code below
> (router, `SpellingParser`, the bar's spelling display) stays and is still tested; to bring it back
> set `RoutingOptions.Spelling = true` and build the grammar with `CommandsYaml.CreateGrammar(path, spelling: true)` from a commands.yaml that
  has spelling commands (Part 2's data/commands.yaml has none since 9 Dec).

## Layer 3 · Speech recognition

| Decision | Choice | What comparable systems / docs do | Why |
|---|---|---|---|
| Final-pass model | **NVIDIA Parakeet TDT 0.6B v2**, int8, through sherpa-onnx's offline recogniser | NVIDIA's model card lists word-level timestamps and automatic punctuation and capitalisation, under CC-BY-4.0 [1]; NVIDIA says it needs no separate punctuation model or ITN [2]. The sherpa-onnx package's own FLEURS test gives 6.48 % WER in English, against 11.16 % for v3 [3]. | Cased, punctuated dictation and command text from one English model, with the per-token times and log-probabilities that word timings and confidence need. Runs in the sherpa-onnx and ONNX Runtime that Layer 2 already ships: no new package. |
| Moonshine (the doc's first choice) | **Not wired in yet**; `IStreamingRecognizer` is the plug point. sherpa-onnx's packaging of Moonshine base stays selectable (`--asr moonshine-base`, download by hand) | Moonshine Voice's streaming models come with their own native library and C API; its transcriber refreshes every 0.5 s by default [4]. | No .NET binding, Windows builds as static libraries, and its model host was unreachable from the build sandbox, so it could not be built or tested here. Moonshine base, which sherpa-onnx does package, repeated words on short commands and returned no text for some 5–12 s passages in this build's tests. |
| Live captions | **NeMo FastConformer hybrid large, cache-aware streaming, 80 ms look-ahead**, transducer branch, through sherpa-onnx's online recogniser; a partial at most every **200 ms** | NVIDIA trained it for "very low-latency streaming" with 80 ms look-ahead [5]. Moonshine refreshes every 0.5 s by default [4]. The doc wants captions under 0.5 s behind the voice (*doc*). | True streaming: each step costs one 80 ms chunk, not a re-decode of the whole utterance, so captions keep pace on one thread. Lower case without punctuation is fine for captions; they are never typed (the final pass is). |
| Caption model licence | Used for the PoC, **flagged**; captions optional (`--live none`, `-NoLive`) | The NGC card puts this model under the NGC Terms of Use, not CC-BY-4.0 [5]. NVIDIA's CC-BY-4.0 multi-look-ahead model covers the same 80 ms setting [6] but has no sherpa-onnx export. | Review before anything ships, or export the CC-BY-4.0 model, or use Moonshine. |
| Process model | Pump + **two worker threads**: live (captions) and final (decoding) | The doc puts decoding on a speech worker (*doc*). | A final never waits behind caption decoding. Order is guaranteed: a final follows its `UtteranceEnded`, finals come in utterance order, no partial of an utterance follows its final. If the live worker falls behind, audio of utterances that have already ended is skipped (the final pass covers them). |
| Commit | **One final per Layer 2 segment, on its endpoint**; none for cancelled segments (*doc*: commit on endpoint) | — | Layer 2 already decided where the utterance ends, with the mode's pause; Layer 3 does not second-guess it. |
| Hotwords | **Per-utterance hotword lists** (`SherpaOnnxCreateOfflineStreamWithHotwords`), modified beam search, 4 active paths, score 1.5 (sherpa-onnx's default), at most 1000 phrases; a `bpe.vocab` rebuilt from `tokens.txt` | sherpa-onnx applies hotwords only to transducers and only with modified beam search, and needs the model's modelling unit and a `bpe.vocab` for English BPE models [7]. Voice Access lets users add words to its vocabulary [8]. | The doc's context biasing: names on screen, app names, the user's words, refreshed per utterance (*doc*). The published Parakeet package has no `bpe.vocab`, so one is derived from its tokens. Measured: the package's sample says "Phoebe"; plain decoding writes "Phebe", with the name as a hotword "Phoebe". Passing all 404 Command-mode phrases instead of 300 cost no measurable decode time. |
| Hotwords by mode | App names in every mode; **all command phrases in Command mode**; while **dictating** only Layer 8's commands and the control phrases (two words or more: "start numbered list", "command mode"); while **spelling** the NATO alphabet and the control phrases; while **asleep** the wake phrases | Dragonfly activates grammars by context [9]. Dragon and Voice Access keep their dictation commands active while dictating [10][11]. | Prose is not pulled towards "open …" or "click …", but the phrases meant to be said mid-dictation, including the way out of dictation, are favoured. One-word phrases ("stop", "select") are left out while dictating. |
| Confidence | Per word: **geometric mean** of its tokens' probabilities (punctuation and bare spaces left out). Per utterance: the **least confident word** | NVIDIA aggregates unit scores into words by mean, minimum or product, and found minimum aggregation lowers the confidence of incorrect words most [12][13]. | Minimum across words catches one garbled word in a command. Within a word the geometric mean, because Parakeet's vocabulary is cased: the first piece of a capitalised word split its probability between "C" and "c" and scored 0.48–0.67 on correctly recognised words, as low as real errors. Used only by Layer 4's dictation rule (threshold 0.6, below). |
| Quiet speech | **Raise** speech quieter than −23 dBFS before the final decode (at most +24 dB, peaks ≤ 0.9); never attenuate | The Parakeet package warns that very quiet input hits a sherpa-onnx front-end issue and says to normalise gain first [3]. | A laptop mic at arm's length is quiet. Layer 2 measures each segment's speech level, so the gain is one multiply. |
| Long utterances | Layer 2's split at a pause after 15 s, hard cut at 20 s (*doc*) | The Parakeet package: decoding long audio in one piece degrades badly; split at silences into 15–20 s chunks [3]. | Already in place; nothing new needed. |
| ONNX Runtime threads | **Spinning off** (`--ort-spin` turns it back on); final pass on half the cores, at most 4; captions on 1 thread | ORT's worker threads spin by default, which "provides faster inference but consumes more CPU cycles, resources, and power" [14]. Moonshine Voice found speech-to-text up to 10× slower on Intel hybrid CPUs until it stopped the spinning and sized its threads to the performance cores [15]; ORT has since bounded spinning for client machines such as Meteor Lake [16]. | Three models (VAD, captions, final) share the CPU, and spinning threads take cycles from each other. Measured here: decodes about 20 % faster with spinning off. sherpa-onnx 2.0.3 passes ORT session settings through a provider config file, which is how they are applied. |
| Start-up | **Warm-up** decodes at load (two lengths, with hotwords); model sizes checked at load, SHA-256 in the download scripts and with `--verify-models` | — | The first real decode fell from 594 ms to 385 ms. sherpa-onnx ends the whole process when a model fails to load, so a truncated download must be caught first. |

## Layer 4 · Mode manager and router

| Decision | Choice | What comparable systems / docs do | Why |
|---|---|---|---|
| Modes | **Command, Dictation, Spelling, Sleep** (*doc*); phrases "command mode", "dictation mode", "default mode", "go to sleep" / "voice access sleep", "wake up" / "voice access wake up" | Voice Access has commands-only, dictation-only and default (both) modes, and sleep / wake-up phrases [8]; asleep, it reacts only to the wake phrase [17]. | Users of Voice Access already know the words. Every mode change is pushed to Layer 2 (`ActivationController.SetMode`), which picks the endpoint pause. |
| Mode by focus | **Auto**: a text field (Edit or Document with a writable value or text pattern) means Dictation, anything else Command (*doc*). "command mode" / "dictation mode" fix the mode until "default mode" | Voice Access's default mode lets commands and dictation mix [8]. | Until Layer 6's snapshot service exists, `FocusWatcher` asks UI Automation for the focused element every 250 ms on an MTA thread (*doc*: UIA off the UI thread). Password fields are reported as such; their content is never read. |
| Command or text while dictating | A phrase is a command only if it **matches a template exactly**, **stands alone** between pauses of at least **300 ms**, and is **recognised confidently** (≥ 0.6) (*doc*) | Dragon treats a phrase with a pause before and after it as a possible command [18]; its "Pause required before commands" defaults to 250 ms [19]. Voice Access's "Wait time before acting" runs from 0.1 s to 3 s, 0.5 s by default [17][20]. | 300 ms equals Layer 2's command endpoint, so a command said mid-dictation is as quick as one in Command mode; it sits between Dragon's and Voice Access's defaults, and `--command-pause` changes it. The 0.6 threshold: commands said while dictating and recognised correctly scored 0.70–0.96 in the test set; calibrate on the week-1 recordings. |
| Pauses inside an utterance | **Split dictated utterances at internal pauses** ≥ 300 ms, found from Layer 2's voiced spans and the recogniser's word timings | Dragon decides at every pause [18]. | The dictation endpoint is 800 ms (*doc*), so "review the budget · next item · book the venue" with 450 ms pauses is one utterance; split, it becomes text, a command and text. |
| Talk key and pauses | A new push-to-talk press, and a release, **count as pauses**; a split for length does not | — | Pressing the key for a phrase isolates it as clearly as silence does. |
| Escapes | **"type …"** forces text; **"command …"** forces a command (*doc*); **talk key + Shift** forces text (*doc*). While dictating, "type" only escapes when the rest would otherwise be a command, and a phrase that is itself a template ("command mode") is never an escape | Voice Access types a command as text with "Type <command>" or "Dictate <command>" [8][11]. | "Type your name." stays a sentence. |
| Generic words | "back", "forward", "click", a bare number, "louder", "quieter" are commands **in Command mode only** | — | People dictate those words on their own; while dictating they must stay text. |
| Spoken punctuation | "comma", "period", "colon" stay **inside the text** for Layer 8 | Dragon users are told not to pause before dictation commands such as "Cap" or "New Line" [10]. | Layer 8 converts punctuation words in place. Structure commands ("new line", "next item") follow the doc's pause rule here; Layer 8 may add Dragon-style inline formatting words later. |
| Spelling | Letters, **NATO alphabet**, digits, number words, symbols, "cap" / "capital" prefix; "backspace [n]", "done", "cancel"; **strict**: one unknown word rejects the whole utterance, nothing is typed | Voice Access spells with "Spell out" and "Spell that" [11]. | Typing half of a misheard spelling is worse than asking again. "spelling mode", "spell out", "spell that" enter it; "done" returns to the previous mode. |
| Several commands in one utterance (added 7 Dec) | **Split into one route each** ("Open Chrome, close Edge." → `app.open`, `app.close`): first at the recogniser's clause breaks (punctuation, "and", "then") when every part matches a template, else the fewest exact matches that cover the phrase; at most 4; only when the whole phrase is not itself an exact command | Dragonfly's continuous command recognition lets commands be spoken together without pausing [21]; Talon chains commands within an utterance unless a rule is anchored [22]. | The 6 Dec laptop run sent "Open Chrome, close edge." to Layer 5 as `app.open {app=chrome close edge}`. A request the grammar cannot split ("Open Notepad and make a numbered list…") still goes whole to Layer 5's LLM. |
| Unconfirmed slot values (added 7 Dec) | A match whose checked slot holds an unknown value ("open note R") is passed on with `Exact = false` | — | Layer 5 fuzzy-matches it or asks "Did you mean…?" instead of acting on it. |
| Filler-only utterances (added 7 Dec) | "um", "uh", "mm-hmm" and the like **on their own** are ignored | Voice agents treat backchannels such as "uh-huh" as noise rather than turns [23]. | With the microphone open they are thinking noises, not commands or text. "Okay" is kept: it can answer a prompt. |
| Commands without a match | In Command mode an unmatched phrase still goes to Layer 5 as a `CommandRoute` with no match | The doc's Layer 5 has the LLM fallback and "Did you mean…?" (*doc*). | Layer 4 never guesses; fuzzy and phonetic matching belong to Layer 5a. |
| Phrase set | Control phrases, Layer 8's dictation commands and the first command set (about 45 ids) built in, with slots `{app}`, `{number}`, `{count}`, `{direction}`, `{keys}`, `{words}`, `{query}`, `{setting}`, `{element}`; stable ids so Layer 5a's YAML can take them over | Wording follows the Voice Access command list ("open …", "switch to …", "show numbers", "show desktop", "what can I say") [8]. | `{app}` is confirmed against the installed apps (Start-menu shortcuts, a stand-in for Layer 7's index), which is what makes "open notepad" exact while dictating. |
| Threading | One loop owns the router; focus reports, Esc and UI requests are queued into it | — | Deterministic and unit-testable; no locks in the rules. |

## Measured here (Linux sandbox, 2 vCPU, final pass on 1 thread)

Test audio: the sample recordings inside the model packages, and a synthetic set spoken by three
Piper text-to-speech voices (lessac, alan, ryan): 20 commands, an 8-line dictated agenda, the agenda
with 450 ms pauses, a sentence with "click save" inside it, and spelling. Synthetic voices
mispronounce more than people do (alan and ryan especially), so these are lower bounds for accuracy
and a check of the rules, not a benchmark.

* **Commands** (Command mode): 50 of 60 transcribed word for word (lessac 19/20, ryan 16/20, alan
  15/20); every correct transcript was routed to the right command or control action. Misheard ones
  went to Layer 5 unmatched ("Go by", "Prose Word") or with a wrong slot ("Open note R").
* **Dictation**: all 12 prose lines stayed text. Of the 12 list and style commands said alone between
  1.3 s pauses, 6 became dictation commands; the other 6 were misheard ("Start numbered lists",
  "Exit lest", "Hold that" for "bold that") and were typed as text, never run as something else.
  Biasing the dictation commands did not change any of these transcripts, in either direction.
* **Pauses inside an utterance**: with 450 ms pauses, all three voices gave text · `dictation.list_next` · text.
* **Embedded command**: "Please click save on the form when you are done." stayed text for all three voices.
* **Spelling**: 9 of 12 utterances spelled correctly ("abc", "D", "123", done); the rest
  ("Hap Delta", "of a Bravo Charlie", "Did I?" for "done") were rejected, nothing typed.
* **Latency**, end of speech → final transcript: commands median 640–670 ms, p95 ≤ 760 ms (320 ms
  endpoint + 320–370 ms median decode); dictation and spelling median 1.1–1.2 s (800 ms endpoint);
  a three-sentence utterance 1.6–1.7 s. Decoding on 2–4 threads on the laptop should cut the decode
  share.
* **Memory**: peak 1.35–1.39 GB with Silero, Parakeet and FastConformer loaded.
* **Confidence**: misheard phrases scored anywhere from 0.47 to 0.90 ("Her man mowed" for "command
  mode": 0.90), so confidence cannot catch recognition errors alone; the exact-match rule does most
  of the work. Hotword-boosted words can score low while correct ("Show numbers." 0.16–0.19 in
  Command mode, where confidence is not used), because the scores are the model's own, not the
  biased search's. Check both on real speech before trusting the 0.6 threshold.
* **Tests**: 171 (170 pass, 1 skipped without `VOICEPC_TEST_AUDIO`).

## First run on the laptop (6 Dec)

Command mode only, in Windows Terminal, push-to-talk; 21 utterances.

* **Worked:** models downloaded and verified; 66 Start-menu app names found; focus followed
  (Windows Terminal, then an accessibility prompt); "Hello." 0.40 s after speech, "Tuesday."
  0.46 s. Speech end → final transcript median 608 ms (decode median 241 ms on 4 threads, 87 ms
  for one word). `dotnet test`: 163 of 165 passed.
* **Fixed on 7 Dec:**
  * One test used an NUnit constraint (`Has.Count` on a lazy sequence) that only the sandbox's test
    shim accepted; the shim now rejects it too.
  * A Windows accessibility prompt (EaseOfAccessDialog) appeared during a hold of more than 8 s and
    took the talk key's key-up, so Layer 2 kept listening for 82 s and Layer 3 transcribed background
    speech, all routed as commands. Lost key-ups are now caught from the end of auto-repeat (1.5 s),
    and start-up says why a Shift shortcut could not be paused (see the Layers 1–2 doc).
  * "Open Chrome, close edge." became `app.open {app=chrome close edge}`; it now yields two
    commands, and unknown slot values are flagged.
  * Filler-only utterances ("Um", "Mm-hmm") were sent to Layer 5; now ignored.
  * One utterance was split by a gap in the audio stream (reported as `DeviceChanged`); the WASAPI
    buffer is now 1 s, the capture thread runs in MMCSS's Audio class, and lost audio prints a
    `[mic] … glitch` line so the cause shows next time. The second run (7 Dec) showed 35 such
    glitches in 8 minutes, idle or not, from the driver; since then a glitch only leaves a small gap
    and the utterance carries on.
* **Open (planned with Layer 5's LLM path):** in Command mode a 300 ms pause ends the utterance
  even while the talk key is held, so a long spoken request with hesitations ("Schedule… a meeting
  on Monday… um, sorry, do it on Tuesday") reaches Layer 5 in pieces. Plan: hold pieces that are
  not a complete grammar command, and send them to the LLM as one request, re-decoded as one
  stretch of audio, when the talk key is released (hands-free: after about 1 s of silence). Voice
  agents handle the same problem with a turn detector on top of VAD, because silence alone cannot
  tell a thinking pause from a finished request [24][25].

## Not verified here

* No dictation, spelling or sleep on the laptop yet, and no human speech in the accuracy figures:
  accuracy, the 0.6 confidence threshold and the hotword score need the week-1 recordings.
* The 7 Dec fixes to the talk key, the capture buffer and MMCSS are Windows-only and were
  compile-checked and unit-tested here.

## Sources

1. NVIDIA — [parakeet-tdt-0.6b-v2 model card](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2) (Hugging Face; licence CC-BY-4.0)
2. NVIDIA NGC — [Parakeet TDT 0.6B v2 collection](https://catalog.ngc.nvidia.com/orgs/nvidia/-/collections/parakeet-tdt-0.6b-v2/-)
3. sherpa-onnx — README of the `sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8` package (re-published 7 Nov 2026; in `models/` after download), from the [asr-models release](https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models)
4. Moonshine AI — [moonshine-voice on PyPI](https://pypi.org/project/moonshine-voice/) (`create_stream(update_interval=0.5)`)
5. NVIDIA NGC — [stt_en_fastconformer_hybrid_large_streaming_80ms](https://catalog.ngc.nvidia.com/orgs/nvidia/nemo/models/stt_en_fastconformer_hybrid_large_streaming_80ms/-) (NGC Terms of Use)
6. NVIDIA — [stt_en_fastconformer_hybrid_large_streaming_multi](https://huggingface.co/nvidia/stt_en_fastconformer_hybrid_large_streaming_multi) (CC-BY-4.0; 0, 80, 480 and 1040 ms look-ahead)
7. sherpa-onnx — [Hotwords (contextual biasing)](https://csukuangfj.github.io/sherpa/onnx/hotwords/index.html); v2.0.3 source, `sherpa-onnx/c-api/c-api.h` (`SherpaOnnxCreateOfflineStreamWithHotwords`, `SherpaOnnxGetOfflineStreamResultAsJson`)
8. Microsoft Support — [Voice access command list](https://support.microsoft.com/en-us/topic/voice-access-command-list-dac0f091-87ce-454d-8d57-bef38d3d8563)
9. Dragonfly — [Context classes](https://dragonfly.readthedocs.io/en/latest/context.html)
10. Nuance — [If commands are being recognized as dictation](https://nuance.com/products/help/dragon/dmp411/enx/dmpe/Content/tshoot/commands_entered_as_text.htm) (Dragon Medical Practice Edition)
11. Microsoft Support — [Dictate text with voice](https://support.microsoft.com/en-US/Accessibility/windows/voice-access/dictate-text-with-voice) ("Type …", "Spell out", "Spell that")
12. NVIDIA Technical Blog — [Entropy-Based Methods for Word-Level ASR Confidence Estimation](https://developer.nvidia.com/blog/entropy-based-methods-for-word-level-asr-confidence-estimation)
13. A. Laptev, B. Ginsburg — [Fast Entropy-Based Methods of Word-Level Confidence Estimation for End-To-End ASR](https://arxiv.org/abs/2212.08703) (SLT 2022)
14. ONNX Runtime — [Thread management](https://onnxruntime.ai/docs/performance/tune-performance/threading.html)
15. Moonshine AI — [moonshine issue #129](https://github.com/moonshine-ai/moonshine/issues/129) and release 0.1.6 (thread spinning on Intel hybrid CPUs)
16. ONNX Runtime — [commit 5743f71](https://github.com/microsoft/onnxruntime/commit/5743f714b1b425b378e644cfa190b276927c7711) (spin back-off; Meteor Lake measurements)
17. Microsoft Support — [Get started with voice access](https://support.microsoft.com/en-us/accessibility/windows/voice-access/get-started-with-voice-access) (sleep state; "Wait time before acting" defaults to Medium, 0.5 s)
18. Nuance — [Dragon for Mac: Recognition modes](https://nuance.com/products/help/dragon/dragon-for-mac6/enx/Content/Introduction/RecognitionModes.html) (a phrase with pauses before and after is a possible command)
19. Dragon NaturallySpeaking 7 User's Guide — [Miscellaneous options](https://www.manualowl.com/m/Sony/ICD-ST25VTP/Manual/71635?page=175) ("Pause required before commands", 250 ms default)
20. ElevenForum — [Change Voice Access "Wait time before acting"](https://www.elevenforum.com/t/change-voice-access-wait-time-before-acting-in-windows-11.40439/) (Instant 0.1 s … Very long 3 s)
21. Dragonfly — [Continuous Command Recognition (CCR)](https://dragonfly.readthedocs.io/en/latest/ccr.html)
22. Talon wiki — [.talon files](https://deploy-preview-243--talon-wiki-refactor.netlify.app/Customization/talon-files) (utterance blocks; anchoring prevents chaining)
23. NVIDIA — [NeMo Labs Voice Agent: turn taking and backchannels](https://docs.nvidia.com/nemo/labs-voice-agent/about/core-concepts/speech-pipeline/turn-taking-backchannels)
24. Deepgram — [Turn detection in voice agents: silence vs VAD vs semantic](https://deepgram.com/blog/turn-detection-voice-agents-silence-vad-semantic-models) (2 Sep 2026)
25. LiveKit — [Turn detector](https://docs.livekit.io/agents/logic-structure/turns/turn-detector/)
