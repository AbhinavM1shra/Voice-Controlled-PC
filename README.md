# Part 2: Understand

Turns recognised speech (`speech.final`) plus the screen (`screen.snapshot`) into a
`mode.decision` and an `intent`, per the frozen contract in [contract/](contract/CONTRACT.md)
(version 1). Pure .NET with no Windows APIs, so it builds and tests on any OS.

| Project | What |
| --- | --- |
| `src/Assistant.Contracts` | Records and enums for every contract message, `ContractJson` (exact wire format), `ISpeechSource`, `IScreenModel`, `IClock`, and an examples.json loader and diff |
| `src/Assistant.Understand` | Block 5 `Routing/ModeRouter`, Block 6 `Commands/CommandEngine`, Block 7 `Dictation/DictationEngine` and `ListStateMachine`, `UnderstandPipeline` |
| `src/Assistant.Harness` | Console harness with `FakeSpeechSource` and `FakeScreenModel` |
| `tests/Assistant.Understand.Tests` | xUnit. Examples A-F come from examples.json; every produced message is validated against contract.schema.json |
| `data/` | `commands.yaml` (command patterns) and `understand.yaml` (thresholds, word lists, app styles) |

```powershell
dotnet test
dotnet run --project src/Assistant.Harness
Get-Content demo/block6-demo.txt | dotnet run --project src/Assistant.Harness
Get-Content demo/block7-demo.txt | dotnet run --project src/Assistant.Harness
```

In the harness, type `click send | 0.93`, or `c c close this | 0.81 | hands_free | stammer`
(`word:0.86` sets one word's confidence), `:app word`, `:list numbered`, `:example C`, `:help`.

## Interpretations beyond the brief

Agreed with the contract owner:

- **`confident` with stammer (example C).** If normalising dropped stammer fragments and word
  confidences exist, `confident` uses the mean confidence of the words that remain. Otherwise
  it uses speech confidence. Intent confidence is still speech confidence x match score.
- **Partial-name matches and clarify (example E).** Score = max(whole-name Levenshtein
  similarity, best same-length word run x `partial_name_factor` 0.72). Clarify when the top two
  candidates are within 0.10 and both are >= `clarify_floor` 0.70; otherwise accept >= 0.80;
  otherwise `kind: none`.

Decided while building (say if you want them changed):

- **`said_alone` for `<control>`.** A free slot would swallow trailing words ("click send when
  you are ready"), so the slot may be no longer than the longest control name on screen.
- **`valid_in_state` when nothing matched** is `true` (example B).
- **Timing.** Utterance end = `t_ms - latency_ms`, start = end - `audio_ms`.
  `t_start_ms`/`t_end_ms` span the matched words when word timings exist, else the whole
  utterance. This reproduces every example.
- **`t_ms` and `intent_id`** come from the shared clock and a counter. Tests replay each
  example's own readings through `ScriptedClock` and `Sequence`.
- **Clarify confidence** is speech confidence; there is no single match score.
- **args.** `matched_phrase` and `match_score` only for slot patterns (as in A, C, E, and not
  D). `kind: none` carries `matched_phrase`, `control_query`, `best_match`.
- **Mode state Part 2 owns.** Sleep (`pause_listening` / `wake up`), spelling
  (`start spelling` / `stop spelling`) and per-app clean/verbatim overrides are applied as soon
  as Part 2 emits them.
- **Lists.** `list_next` in a rich-text field has marker `""` (the editor continues the list
  on Enter); in plain text it types the next number.
- **Self-correction confidence** (0.93 in example B) is a per-marker value in `understand.yaml`.

Block 7 (dictation):

- **Verbatim style** (terminals, code editors, or "verbatim mode") types the words exactly:
  no cleanup and no added punctuation. Only the escape word is dropped.
- **Order matters.** Repeats are found after fillers are removed, so "we should uh we should"
  is a repeat (example B). The second occurrence is the one removed. Chained corrections
  ("Tuesday no Wednesday no Thursday") keep the last.
- **Proper noun** means a capitalised word that doesn't start a sentence; "I", "I'm" and the
  like don't count. **Numbers** are any word with a digit, plus the number words.
  **Negations** come from the list in `understand.yaml`.
- **Closed classes** are word lists plus shape patterns (`closed_class_patterns`: digits,
  clock times like `3:30pm`). Both words around the marker must be in the same class.
- **Only fillers** ("um uh") give `kind: none`, `action: none`, since there's nothing to type.
- **removed[]** has one entry per deletion: fillers one word each, a repeat or correction as
  one span. `conf` appears only on self-corrections, as in example B.
