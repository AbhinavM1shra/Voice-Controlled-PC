# Contract changes pending agreement

Additions Part 2 makes or proposes on top of contract v1. **The version stays 1**: nothing here
renames or removes a field, and every message still validates against `contract/contract.schema.json`.
The changes to the contract files are the new `action.result` message (below): one more message
type, nothing existing touched; the new intent action `format`; and seven more actions for the
V1 gate (review issue 5): new values in the action enums, also additive. Agree these with the contract partner before v2;
see also the v2 proposal doc (changes C1-C10, decisions D1-D6).

## Schema additions (optional fields)

| Addition | Where | Why |
| --- | --- | --- |
| `grid_shown` (boolean) | `screen.snapshot` | Added 16 Dec (screen perception, Week 3): the mouse grid is on screen. While it is, `click_number` means a grid cell: no target, `args.grid: true`, `args.number` 1-9, and `args.zoom: true` for a bare number (zoom into the cell) or false for "click N" (click its centre). Left out when the grid is not shown. |
| `numbers_shown` (boolean) | `screen.snapshot` | Added 28 Dec: whether the numbers overlay is on screen. False: "click 9" is the control called 9 (an `invoke`), and a bare number with no control of that name is kind none, reason `no_such_number`, `args.numbers_shown: false`. Before, it clicked control c9, which nobody could see. Left out when not known: a number then means control c<number>, as before. |
| `controls[].source` (`ocr` / `uia_ocr`), `controls[].source_confidence` (0-1) | `screen.snapshot` | Added 16 Dec (screen perception, Week 2): controls that came from OCR. `ocr` is text read off the screen with no UI Automation element: Block 10 clicks the centre of its rect (only if the window has not moved and nothing covers the spot). `uia_ocr` is an unnamed clickable element named from the text inside it. They come after UI Automation's controls, so the ids the numbers overlay shows do not move. Left out for UI Automation's own controls. Windows.Media.Ocr gives no confidence, so `source_confidence` is left out for now. |
| `focused_field.text_before` (string) | `screen.snapshot` | Added 12 Dec (dictation formatting): up to 120 characters before the caret, from UI Automation's text pattern, so dictated numbers follow the document's style. Never read for password fields. Optional: left out when unreadable. |

## In use now (inside v1's open `intent.args`)

| Addition | Where | Why |
| --- | --- | --- |
| `args.ask_first: true` | any command | Added 28 Dec: the words were heard too unsurely to run and too surely to drop (`thresholds.held_ask_from`, `hands_free_ask_from`), or only sound like the command. Block 9 asks at any confidence. |
| `args.as_said: true`, `args.says` | the first step of a command read from the words, any action | Added 28 Dec: "google ...", "search for ... on youtube", "open youtube", "go to github.com", "open a new tab" and "next tab" are read from the words, without the model; since 29 Dec most everyday commands are (see the end of this file). Block 9 takes such a plan as a command the grammar knows. `says` is what the whole of it does, for the bar. The sites are in `understand.yaml` (`websites`). |
| `args.sounds_like` (0-1), `args.meant` | any command | Added 28 Dec: the words heard ("goes this stab") are no command but sound this much like this one ("close this tab"). Only with the talk key held, always with `ask_first`, except scrolling, sound, brightness, page up and down, and the numbers. `meant` (29 Dec) is the command in words, when it was found by changing the words heard ("show all winners": "show all windows"). |
| kind `none`, `reason: "nothing_to_do"`, `args.why` | a command read from the words | Added 29 Dec: understood, and there is nothing to do: `why` says it for the bar ("Spotify is not open"). Never sent to the model. |
| `args.if_there: true` | a step of a plan | Added 29 Dec, inside Block 6b only: a step whose control is not on the screen is passed over instead of failing the plan ("close without saving": "Don't save" is pressed only when it is asked). |
| `args.vision` (`mark` / `point`), `args.point` [x, y], `args.window_rect` [x, y, w, h], `args.name` | a step the vision model planned (6b) | Added 17 Dec (vision, Week 2): `mark` is a step on a control the model picked by the number drawn on the screenshot (click_mark); `point` is a step from a point it picked (click_point). A point on a control becomes a normal targeted step. A point on no control is `click_number` with **no target**, `args.point` in physical screen pixels, `args.window_rect` (the window's visible frame when the image was taken) and `args.name` (what the model said is there): Block 10 clicks it only if the window in front is still in the same place, the point is inside it and no other window covers it (otherwise `target_gone`). Left out for steps planned without an image. |
| `args.only_if_open: true` | `switch_app` before a close or minimize of the same utterance | Added 28 Dec: `switch_app` opens an app that is not open (result `app.opened`), only for a spoken command and not for a plan's step. With this it doesn't: "close X" must not open X. |
| `args.exact_keys: true` | `press_keys` said word for word | Added 28 Dec: the keys were heard as a command phrase, so Block 9 asks about them below its usual bar (from 0.10 instead of 0.60) and runs them from 0.85 as before. Not set for a plan's keys. |
| intent kind `none`, `reason: "slm_answers"` | a question or small talk (talk and act) | Added 21 Dec: everything the planner planned was a `reply` step: the model's answer is shown on the bar (and printed); nothing runs. Silent for Block 11's heard hint. Chat history (questions and answers) stays in Part 2's memory only. `args.chat_from` (`slm_not_a_command` / `slm_invalid`): a question-shaped sentence whose plan came to nothing was answered instead (field log, 21 Dec). `args.chat_held: true`: hands-free, every answer was held back (no address word, no recent answer), so nothing was shown. Both are also in voice-log `route`. |
| `args.composed: true`, `args.layout` [{`style`, `text`}], `args.composed_words`, `args.compose_ms` | `type_text` of text the planner wrote | Added 21 Dec (talk and act): "open notepad and write a thank-you note" types text the model wrote. `args.text` is the same words as plain lines ("- " and "1. " items, blank lines between paragraphs); `args.layout` is the same text in blocks, `style` one of `heading_1`, `bullet`, `numbered`, `normal`. Block 10 types the layout with the editor's own styles in a rich-text field (Word, Outlook) and `args.text` anywhere else. "scratch that" removes it as it removes a dictation. |
| `args.confirm_text: true` | `type_text` with `args.composed` | Added 21 Dec: written text longer than `chat.compose_confirm_over_words` (0: never). Block 9 asks first, reason `written_text`. |
| `args.recovery: "rewrite"` | `delete` with `scope: last_dictation` | Added 21 Dec: "make it shorter" takes out the text the planner wrote last; a `type_text` with the rewritten text follows. |
| intent kind `none`, `reason: "slm_says"`, `args.slm_say` | a question about the screen | Added 17 Dec (vision, Week 2): the model answered instead of acting (say tool), for example "what's the subject of this email". The bar shows the answer; nothing runs. |
| `args.control_source` (`ocr` / `uia_ocr`) | a command whose `<control>` matched a control OCR found | Added 16 Dec (screen perception, Week 4): copies the matched control's `source`, so the utterance log can tell OCR targets from UI Automation ones when the source factors are tuned. Left out for UI Automation's own controls. |
| `args.formatted[]` (`rule`, `from`, `to`) | dictation `type_text` | Added 12 Dec (dictation formatting): each rewrite the formatter made ("five hundred dollars" -> "$500", rule `currency`). Left out when nothing was rewritten. `verbatim` keeps what was said. |
| `args.implicit_list: true` | `list_start`, `list_next`, `list_end` made from a spoken list | Added 12 Dec: "I need three things one milk two eggs" was heard as a list, with no "start list" said. Same actions and args as the spoken commands. |
| `reason: "no_control_match"` | kind none from a `<control>` phrase | Every command kind none now says why; block 6b branches on it. |
| `reason: "slm_invalid"` | kind none after block 6b | The SLM answered, but validation rejected it (not a number, a number not on the menu, no app name for an app item). `args.slm_rejected` says what. `args.slm_reject` (17 Dec 2026) says it as a code with no words, for the field log: `invalid_call`, `unsaid_text`, `too_many_steps`, `no_search_box`, `not_on_screen`, `step1_not_found`, `not_a_menu_number`, `invalid_pick`, `no_address_bar` (a website first, with no browser in front). |
| `reason: "slm_unavailable"` | kind none after block 6b | The SLM timed out (slm.timeout_ms) or the service died mid-call. |
| `reason: "slm_not_a_command"` | kind none after block 6b | The SLM answered 0: the words are not a request to the computer. Silent: nothing for the user. |
| `reason: "slm_not_confident"` | kind none after block 6b | The SLM picked a menu item, but the server's probability for it is below `slm.min_answer_confidence`. Silent. |
| `reason: "slm_other_app"` | kind none after block 6b | The words name an app other than the focused one ("click send on whatsapp" in Outlook): the menu only holds this screen's controls, so the pick would act on the wrong app. `args.slm_rejected` names the app. A pick that opens or switches to that app passes. |
| `reason: "slm_plan_needs_v2"` + `args.steps` | kind none after block 6b | A valid 2-3 step plan. v1 has no `kind: "plan"`, so it travels as kind none with the validated steps; Part 4 can ignore it until v2. Not emitted now: the model answers with one menu number, which cannot express a plan. |
| `args.grammar_reason` | kind none after block 6b | The grammar's own reason, kept when 6b replaces `reason`. |
| `args.source: "slm"`, `args.slm_latency_ms`, `args.model` | every intent block 6b touched | Shows which intents came from the model, how long it took, and which model. |
| `args.slm_mode: "tool_calls"` | every command block 6b made with tool calls | Added 9 Dec (issue 7, decision 5): the intent came from a tool call (Qwen3-4B), not a menu pick. Its confidence is speech x 0.75: tool calls carry no token probabilities. |
| `args.plan_id`, `args.plan_step`, `args.plan_steps` | each step of a block 6b plan | Added 9 Dec (issue 7). Several tool calls in one answer: one command intent per step, in order, same `utterance_id`, new `intent_id`s; `plan_id` is the first step's `intent_id`, `plan_step` counts from 1, `plan_steps` is the total (at most `slm.max_plan_steps`, 5). Block 9 asks once for the plan, on step 1. A one-step answer has none of these. This replaces `slm_plan_needs_v2` for tool calls: every step is a v1 command, so no schema change. |
| `args.heard`, `args.matched_phrase`, `args.reason` | every command kind none | Already in use since the command-mode work; listed here for completeness. |
| `reason: "needs_v2_action"` + `args.v2_action` (+ `args.amount`) | kind none from Block 6 | A short form ported from the partner's Block 5 whose action v1 does not have: "forward" (`go_forward`), "louder" / "quieter" (`volume_up` / `volume_down`), "click", "click here", "click that" (`click_pointer`). Command mode only; never sent to 6b. Becomes a command once v2 adds the action. A bare number was `click_number` here until 9 Dec; it is a command now (see `click_number` below). |
| `reason: "no_such_number"` + `args.number` | kind none from Block 6 | Added 9 Dec (review issue 5). "click 9", or a bare "9" in command mode, when the snapshot has no control `c9`. Block 10's dropped result says `failed.no_such_number {number}`. Never sent to 6b. |
| `set_mode` with `args.mode: "default"` | "default mode", "auto mode" | Drops a spoken "command mode" / "dictation mode", so focus decides again. Block 11 says `mode.changed {mode: "default"}`. |
| Several `mode.decision` + `intent` per utterance in command mode | "open notepad and switch to word" | Chained commands (ported from the partner's Block 5): one pair per command, in order, same `utterance_id`, as the pause rule already does while dictating. No new field. |
| `args.recovery`, `args.from_utterance_id` | intents made by "type that" / "make that a command" / "scratch that" | Recovery commands (Part 2's Block 6). `recovery` is `type_that`, `make_that_a_command` or `scratch_that`; `from_utterance_id` is the earlier utterance whose words were used. The intent has this utterance's `utterance_id`, `t_start_ms` / `t_end_ms` (where the recovery phrase was said) and its confidence (the user has seen or heard the words back and vouches for them). A dictation intent's `verbatim` and `removed[].word_index` refer to the earlier utterance's words. |
| "type that" -> `mode.decision` (mode `dictation`) + kind `dictation` `type_text` | "type that", "type it" | Types the last words heard (not a recovery phrase, not a setting such as "command mode"), cleaned as Block 7 would for the focused field. `mode.decision.normalized_text` and `checks` are those words'. |
| "make that a command" -> `delete` with `args.scope: "last_dictation"`, `args.intent_id`, then the words' own `mode.decision` + `intent` | "make that a command", "make it a command", "that was a command" | Two pairs, same `utterance_id`. The delete names the last `type_text` Part 2 sent (only while nothing but settings came after it); Block 10 presses Backspace for the length it logged for that intent. Then the same words routed as a command through Blocks 5 and 6 (6b may still pick one for a kind none). v1's `delete` has no args; these are new. |
| "scratch that" -> `delete` with `args.scope: "last_dictation"`, `args.intent_id` | "scratch that" | One pair: the same delete as "make that a command", and nothing after it. "delete that" / "delete it" stay a plain `delete` with no args (`not_supported` in Block 10), since in command mode they can mean the selection. |
| `reason: "nothing_heard"`, `reason: "no_dictation"` | kind none from a recovery command | "type that" with nothing heard yet; "make that a command" or "scratch that" with no dictation since the last command (or that dictation already removed). Silent; never sent to 6b. |
| `reason: "noise"` | kind none from dictation | Added 10 Dec (practice-run gap 4). At most `thresholds.noise_dictation_max_words` (2) words heard below `thresholds.noise_dictation_below` (0.30): dropped, not typed. Silent on the bar ("too faint to type" in the history); "literal ..." is always typed. |
| `args.item_empty` (boolean), `args.erase_chars` (integer) | `list_end` | Added 9 Dec (review issue 4). No screen model reads lists, so Part 2 keeps the list it started across utterances and says whether the item being ended is still empty (nothing dictated since "start list" / "next item"). Block 10 then presses Enter once instead of twice; in plain text it presses Backspace `erase_chars` times instead, over the indent and marker it typed to start that item. |
| `args.level` (integer), `args.indent` (string) | `indent`, `outdent` | Added 9 Dec. `level` is the item's nesting level afterwards (0: top level). `indent` is what plain text (Markdown) adds or removes per level: two spaces under `"* "`, three under `"1. "`. Rich-text fields use Tab / Shift+Tab and ignore it. |
| `args.already: true` | `outdent` | Added 9 Dec. Outdent at the top level: Block 10 does nothing and answers `already` with `list.already_outdented`. |
| `marker` with the level's indent | `list_next` in plain text | `list_next`'s `marker` now starts with the item's indent (`"  * "` at level 1); still `""` in rich text, where the editor continues the list on Enter. |
| `v2_action: "show_help"` | kind none `needs_v2_action` from "what can i say", "show commands", "show all commands" (`what_can_i_say`) | Added 9 Dec (issue 7): commands.yaml is now the one grammar, and his bar opens its help panel for this id, so the phrase moved here from his `BuiltInPhrases`. v1 has no help action, so it travels like "louder". Not command-mode only. |
| No phrase sends `set_mode` `args.mode: "spelling"` | commands.yaml | Removed 9 Dec (issue 7): spelling was shelved on 7 Dec, so `spelling_mode` and `stop_spelling` left commands.yaml. The value stays valid in the contract; nothing emits it. No format change. |

## Proposed for v2 (needs a schema change, so not emitted yet)

| Change | Why |
| --- | --- |
| `intent.kind: "plan"` (with an action such as `run_plan`) and `args.steps` | Multi-step requests ("click send on whatsapp": switch app, then click). The schema's `kind` enum and the contract tests reject it today. Once agreed, `slm_plan_needs_v2` becomes `kind: "plan"`: a one-line change in `SlmEscalation.Map`. |
| `steps[].control_name` | A step after `switch_app` / `open_app` acts on a window that is not in the current snapshot, so it cannot have a `control_id`. Part 4 resolves the name once that window's snapshot arrives. Block 6b no longer produces it: the model picks from the current screen's menu, which has nothing from the next window. Still needed if plans across apps are wanted. |
| Actions `go_forward`, `volume_up`, `volume_down`, `click_pointer`, `show_help` | The partner's short forms (and his full commands "go forward", "volume up") need them; today they travel as kind none `needs_v2_action` with `args.v2_action`. Part of C1 (new intent actions) in the v2 proposal. (`click_number` was added on 9 Dec: see below.) |
| The rest of review issue 5's list | Snap, show desktop, double-click, right-click, the grid, volume, settings, "what can I say", and Shift held to force typing (`Segment.ShiftHeld`). Not started. |

## Added: `action.result` (Block 10 -> Block 11)

Block 10 (the action executor) sends one `action.result` after **every** intent, including the
ones Block 9 (the safety gate) drops or asks about. Block 11 (spoken feedback through the user's
screen reader) reads it. It is a new message type, so nothing that exists changes and **the
version stays 1**.

Files:
- `contract/contract.schema.json`: new `$defs["action.result"]` and its `oneOf` entry. `say` and
  `undo` are defined inside it, not as separate `$defs`, because the contract tests require the
  `$defs` keys to be exactly the message types.
- `contract/action-result-examples.json`: 7 examples (done, already, failed target_gone, blocked
  elevated_window, blocked focus_changed, needs_confirm, done type_text with `sensitive: true`).
  `examples.json` is unchanged.
- C#: `ActionResult`, `SayMessage`, `UndoStep`, `ActionErrors` and `SayKeys` in
  `src/Assistant.Contracts/ActionResult.cs`; enums `ActionStatus`, `ExecMethod` and
  `MessageType.ActionResult`.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `type`, `v`, `t_ms` | `"action.result"`, `1`, integer | As in every message. |
| `intent_id`, `utterance_id`, `snapshot_id` | integer | Copied from the intent. |
| `action` | an intent action | Copied from the intent. |
| `target` | object or null | Copied from the intent (same shape). |
| `status` | `done` · `already` · `failed` · `blocked` · `needs_confirm` · `dropped` · `not_supported` · `cancelled` · `timeout` | What happened. |
| `verified` | boolean or null | true: the change was seen. false: acted, but no change was seen. null: nothing to check (nothing was done, or the action cannot be checked). |
| `method` | `shell` · `win32` · `ui_automation` · `keyboard` · `mouse` · `internal` · `none` | How it acted. `none`: no OS call was made. |
| `state_before`, `state_after` | string or null | For example `"off"` and `"on"`. |
| `error` | string or null | An error code (below); null when nothing went wrong. |
| `sensitive` | boolean | The focused field is a password. **Block 11 must never speak the typed text.** |
| `say` | `{key, args}` or null | A message key for Block 11 and its values; null means stay silent. Keys, not sentences. |
| `undo` | `{action, args}` or null | How to reverse it on the same target, for example `{"action": "toggle", "args": {"state": "off"}}`. null: cannot be reversed. |
| `exec_ms`, `verify_ms` | integer | Time spent acting, and time spent checking it worked. |

What each status means:
- **`done`**: the action ran (`verified` says whether the change was seen).
- **`already`**: nothing to do; for example, Bold was already on.
- **`failed`**: tried and it did not work, or the target was not there.
- **`blocked`**: a pre-flight check stopped it before any input was sent.
- **`needs_confirm`**: Block 9 wants a yes first: confidence between 0.60 and 0.85, or a risky
  command at any confidence from 0.60 (a block 6b pick, `close_window`, an invoke on a control
  named in `risk_words`). The intent waits 10 s for a yes; a later `dropped` result follows if
  the user says no or the time runs out.
- **`dropped`**: Block 9 dropped it (kind `none`, or confidence below 0.60), the user said no, or
  the question expired.
- **`not_supported`**: no handler for this action yet.
- **`cancelled`**: `stop` cancelled it while it ran or waited.
- **`timeout`**: it did not finish in time (3 s; 10 s for `open_app`).

Error codes (`ActionErrors`):

| Code | Status | Meaning |
| --- | --- | --- |
| `focus_changed` | blocked | The foreground app is not the one in the intent's snapshot. |
| `elevated_window` | blocked | The foreground app runs as administrator and the assistant does not; Windows would silently drop the input. |
| `keys_held` | blocked | Shift, Ctrl, Alt or Win was still held down after 300 ms. |
| `terminal_enter` | blocked | `new_line` / `new_paragraph` in a terminal would run a command. |
| `target_gone` | failed | The control was not found on screen within 1.5 s. |
| `not_enabled` | failed | The control is disabled. |
| `pattern_missing` | failed | The control cannot do this action (no UI Automation pattern and no fallback). |
| `app_not_found` | failed | `open_app` / `switch_app`: an app this version does not know, not installed, or no window of it. |
| `app_didnt_open` | failed | `open_app`: no new window appeared within 8 s. |
| `not_changed` | failed | The action ran but the state read back is unchanged. |
| `app_not_responding` | timeout | The action did not finish in time. |
| `unknown_action` | not_supported | No handler for this action yet. |
| `exception` | failed | An unexpected error; the act log has the details. |
| `nothing_to_delete` | failed | `delete` of the last dictation: what Block 10 typed last is not that `args.intent_id` (something else acted since, or the typing did not finish), or focus is no longer in the element it was typed into. Nothing is removed. |
| `nothing_to_format` | failed | `format` with `scope: "that"`: Block 10 typed nothing since its last other action, or focus is no longer in the element it typed into. Nothing is pressed. |
| `duplicate_intent_id` | dropped | Block 8 (the intent bus): an intent with an `intent_id` it had published already. It never reached Block 9; nothing was done, `method` is `none`, `say` is null. Made by Block 8, so it is not in Block 10's act log. |
| `dialog_waiting` | blocked | `close_window` on the dialog the last `close_window` opened (for example Word's "Save changes?"), while it is still open and within 5 minutes: closing it would press its Cancel and the next close would ask again, so Block 10 leaves it, with no OS call. Block 11 tells the user to answer it. Any other window, other dialogs included, closes as before. |

Say keys (`SayKeys`), with the args each one carries:

| Key | Args | When |
| --- | --- | --- |
| `confirm.ask` | `action`, `name`, `reason` (`confidence` · `slm` · `close_window` · `risky_control` · `risky_keys`; added for the risk rules, `risky_keys` on 9 Dec); `plan_steps` when the question is for a whole 6b plan (issue 7) | needs_confirm |
| `confirm.plan_step` | `action`, `name`, `step`, `of` | needs_confirm for a later step of a 6b plan (issue 7): it waits for the answer to the plan's question, asked on step 1. Block 11 asks nothing more. |
| `confirm.rejected` | `action`, `name` | The user said no |
| `plan.step_skipped` | `action`, `name`, `step`, `of` | dropped: a later step of a 6b plan that did not run because the plan's question got a no, no answer or a newer question (stop gives cancelled instead) |
| `not_supported` | `action` | No handler |
| `clarify.ask` | `question`, `options` (list of names) | kind clarify (`ask_user`) |
| `stopped` | `cancelled` (count) | `stop` |
| `listening.paused` | | `pause_listening` |
| `mode.changed` | the set_mode args (`mode` or `dictation_style`) | `set_mode` |
| `captions.on`, `captions.off` | | `captions_toggle` |
| `failed.app_not_responding` | `app` | timeout |
| `failed.error` | `action` | exception |
| `blocked.focus_changed` | `app` (the app the intent was for) | blocked |
| `blocked.elevated_window` | `app` | blocked |
| `blocked.keys_held` | `keys` (list, for example `["ctrl"]`) | blocked |
| `blocked.terminal_enter` | | blocked |
| `failed.target_gone`, `failed.not_enabled`, `failed.not_changed` | `name` | failed |
| `failed.pattern_missing` | `name`, `action` | failed |
| `toggle.on`, `toggle.off`, `toggle.already_on`, `toggle.already_off` | `name` | toggle |
| `invoke.done` | `name` | invoke |
| `expand.done`, `expand.already`, `collapse.done`, `collapse.already` | `name` | expand / collapse |
| `focus.done` | `name` (what now has focus) | focus |
| `scroll.done` | `direction`, `amount` | scroll |
| `scroll.already` | `direction` | Already at the top or bottom |
| `app.opened`, `app.switched` | `app` | open_app / switch_app |
| `app.opening` | `app` | Added 28 Dec: open_app has started the app and did not wait for its window any longer, because something else was said. Status `done`, `verified` null, `state_after` `opening`. |
| `failed.app_not_found`, `failed.app_didnt_open` | `app` | open_app / switch_app |
| `window.minimized`, `window.closed` | `app` | minimize_window / close_window |
| `close.dialog_shown` | `app` | A dialog (for example "Save changes?") appeared instead of closing. Block 11: "<app> wants an answer before it closes. Say “click save”, “click don't save” or “click cancel”." |
| `close.still_open` | `app` | Asked to close; the window is still there and no dialog was seen |
| `close.answer_dialog` | `app` | close_window on the dialog the last close opened: left open (see `dialog_waiting`). Block 11: "<app> is still waiting for an answer. Say “click save”, “click don't save” or “click cancel”." |
| `copy.done`, `paste.done`, `undo.done`, `go_back.done`, `select.all`, `new_line.done`, `new_paragraph.done` | | Keys |
| `typed` | `chars`, `text` | type_text |
| `typed.password` | `chars` (never the text) | type_text into a password field |
| `deleted.dictation` | `chars` | "make that a command" or "scratch that": the last dictation's text was removed |
| `failed.nothing_to_delete` | | "make that a command" or "scratch that": nothing removed (see `nothing_to_delete`) |
| `failed.no_dictation` | | Added 9 Dec (review issue 6). The dropped result of Part 2's kind none `no_dictation`: "scratch that" or "make that a command" with no dictation since the last command. The bar shows "Nothing to scratch: no dictation since the last command." |
| `failed.not_caught` | | Added 10 Dec (practice-run gap 3). Block 9 dropped a command below the ask band (0.60). The bar shows "Didn't catch that. Say it again." as a failed step, with the error earcon. |
| `failed.not_supported_yet` | `action` | Added 10 Dec (practice-run gap 1). The dropped result of Part 2's kind none `needs_v2_action`; `action` is its `v2_action` ("volume_up"). The bar shows "Not supported yet: volume up." |
| `help.shown` | | Added 10 Dec (practice-run gap 1). "What can I say" (`needs_v2_action`, `v2_action: show_help`): the bar opens its help panel. |
| `list.started` | `list_type` (`bullet` · `numbered`) | list_start |
| `list.next` | `item_number` (numbered lists only) | list_next |
| `list.ended` | | list_end |
| `list.indented`, `list.outdented` | | indent / outdent |
| `list.already_outdented` | | outdent at the top level (status `already`) |
| `format.done` | `style`, `scope` | format |
| `format.already` | `style`, `scope` | "bold on" when Block 10 already turned bold on in this field, or "bold off" when it did not (status `already`) |
| `failed.nothing_to_format` | `style` | format of "that" with nothing to format (see `nothing_to_format`) |
| `keys.pressed` | `keys` (as shown: "Ctrl+S") | press_keys |
| `numbers.shown` | `count` | show_numbers on |
| `numbers.hidden` | | show_numbers off (status `already` if none were shown) |
| `window.maximized`, `window.restored` | `app` | maximize_window / restore_window (status `already` if it was so) |
| `cut.done`, `redo.done` | | Keys |
| `failed.no_such_number` | `number` | The dropped result of Part 2's kind none `no_such_number` ("click 9" with no 9 on screen) |
| `heard.type_that` | `heard` (the words) | A dropped command-mode kind none that no SLM pick replaced, for reasons `no_match`, `not_valid_in_state`, `not_said_alone`, `not_confident`, `no_control_match`, `slm_not_a_command`, `slm_unavailable`, `slm_invalid`. Block 11: "Heard '<heard>'. Say 'type that' to type it." Not for `needs_v2_action`, `slm_not_confident` (silent by design), `slm_other_app` or a recovery's own kind none. Dropped results had no `say` before. |

The act log (`logs/act-log.jsonl`) leaves the say args that carry words (`text`, `heard`)
out of its lines; Block 11 still gets the whole result.

`CONTRACT.md` has no field reference for `action.result` yet: until the contract partner agrees
the addition, this section is the reference.

## Added: intent action `format` (review issue 4, 9 Dec)

The first additive contract-v2 action, agreed with the user for issue 4 (formatting). Like
`action.result` it touches nothing that exists, so **the version stays 1**.

Files:
- `contract/contract.schema.json`: `"format"` after `"new_line"` in all three action enums
  (`intent.action`, `action.result.action`, `action.result.undo.action`).
- C#: `IntentAction.Format`, after `NewLine` (the contract tests compare the enums with the
  schema's lists in order); `ActionErrors.NothingToFormat`; the `format.*` and `list.*` say keys
  in the table above.
- `data/commands.yaml`: the `format_*` commands.

| Arg | Values | Meaning |
| --- | --- | --- |
| `style` | `bold` · `italic` · `underline` · `heading_1` · `heading_2` · `heading_3` · `normal` | What to apply. |
| `scope` | `that` · `on` · `off` · `paragraph` | `that`: the last dictation Block 10 typed, still in the same element. `on` / `off`: what is typed next. `paragraph`: the caret's paragraph (headings, normal text). |

Phrases: "bold that", "make that bold", "italicize that", "make that italic", "underline that";
"bold on" / "start bold", "bold off" / "stop bold" / "end bold", and the same for italics and
underline; "heading one" (or "1", or "make that a heading") to "heading three"; "normal text".
The target is the focused field. "make it bold" and "bold this" are not phrases: block 6b keeps
them as toggles of the app's Bold button.

Block 10 uses the editor's own keys in a rich-text field (`focused_field.kind: rich_text`:
Word, Outlook): Ctrl+B / I / U, with the last dictation selected first for `that`;
Ctrl+Alt+1..3 for headings; Ctrl+Shift+N for normal text. Anywhere else it types Markdown:
`**`, `*` or `<u>` .. `</u>` around the dictation or for on / off, and `# ` to `### ` at the
start of the line. Normal text outside rich text and any format in a terminal are
`not_supported`. On / off is remembered per app and field, so a repeat answers `already`.
After a format the last dictation is still the last ("scratch that" removes it, with the
Markdown marks).

## Added: priority commands for the V1 gate (review issue 5, 9 Dec)

The user chose to add a prioritised batch of the missing commands for the 18 Dec V1 gate,
additively like `format`, so **the version stays 1**. Seven new actions, after `format` in all
three schema action enums and in `IntentAction`, in this order: `press_keys`, `click_number`,
`show_numbers`, `maximize_window`, `restore_window`, `cut`, `redo`. v1's own `restore` is left
alone: Block 10 classes it as a field action, so it is not the window's restore, and it stays
`not_supported`.

| Action | Args | Target | Phrases | Block 10 |
| --- | --- | --- | --- | --- |
| `press_keys` | `keys`: wire names pressed together, modifiers first (`["ctrl", "s"]`). Names: `ctrl` `alt` `shift` `win`, `a`..`z`, `0`..`9`, `f1`..`f12`, `enter` `escape` `tab` `space` `backspace` `delete` `insert` `home` `end` `page_up` `page_down` `up` `down` `left` `right` (`KeyWireNames`). At most one key that is not a modifier. | none | "press &lt;keys&gt;": "press control s", "press alt f4", "press the enter key", "press page down" | One chord of marked input. An unknown name is `not_supported`. No undo. |
| `click_number` | `number` (and `amount`, as every `<number>` slot) | control `c<number>` of the snapshot | "click &lt;number&gt;", "click number &lt;number&gt;", a bare number in command mode | The same as `invoke` on the target. |
| `show_numbers` | `state`: `on` · `off` | none | "show numbers", "numbers on"; "hide numbers", "numbers off", "clear numbers" | Draws number N on control `cN` through a numbers overlay. **No overlay is built yet**, so it is `not_supported`; "click N" works anyway against the same numbering. |
| `maximize_window` | | focused window | "maximise / maximize window", "... this" | WindowPattern, then ShowWindow SW_MAXIMIZE; verified by IsZoomed. Undo `restore_window`. |
| `restore_window` | | focused window | "restore window", "restore this", "unmaximise / unmaximize window" | Normal size from maximised (or minimised). Undo `maximize_window` (or `minimize_window`). |
| `cut` | | focused field | "cut", "cut that", "cut it" | Ctrl+X, verified by the clipboard like `copy`. Undo `undo`. |
| `redo` | | focused field | "redo", "redo that" | Ctrl+Y. Undo `undo`. |

- **"press" and controls.** "press &lt;keys&gt;" matches only when every word is part of a
  key name, so "press send" is still `invoke` Send. When the words are key names, the keys win:
  "press home" presses Home even if a Home button is on screen ("click home" clicks it).
- **Numbering.** Number N is control `cN`: the screen model numbers `screen.controls` from 1 in
  its own order. Part 2 resolves the target from the intent's snapshot. A future overlay must
  draw the numbers from the same snapshot's ids and redraw whenever a new snapshot arrives, or
  what the user sees and what "click N" clicks can disagree.
- **Block 9.** press_keys asks first (`confirm.ask` reason `risky_keys`) for chords that close,
  send or delete: Alt+F4, Ctrl+F4, Ctrl+W, Ctrl+Shift+W, Ctrl+Q, Ctrl+Enter, Alt+S, Ctrl+D, and
  anything with Delete (`SafetyOptions.RiskKeys`). `click_number` on a control named in
  `risk_words` asks like "click Send" (`risky_control`).
- **Block 6b** never picks `press_keys` or `click_number`: one menu number cannot carry the keys
  or the number (`slm.menu_exclude`).
- **Not done** (the rest of issue 5): see "Proposed for v2" above.

## Block 8 (intent bus): no message changes

Block 8 carries `intent` and `action.result` unchanged. What it adds is a rule about
`intent_id`: every source draws ids from Block 8's one counter, so ids are unique across sources
and increase in the order Block 9 sees them. A source with no counter of its own may publish
an intent with `intent_id` 0, which the schema does not allow; Block 8 gives it the next id
before Block 9 or any observer sees it, so no message with id 0 is ever emitted. The one new
error code is `duplicate_intent_id`, in the table above.

17 Dec 2026: `IIntentRunner.AskAgain()` (and `IntentBus.AskAgain()`): the question waiting for a yes gets its whole time again, when an answer was heard but not clearly enough to take. It has a default (does nothing, returns false), so a runner without it compiles and behaves as before. No message changes.

## Block 11 (his status bar): intents from its buttons, no field changes

The bar's stop and mode buttons publish ordinary v1 `intent`s on Block 8 with
`source: "pointer"`, `kind: "command"`, `confidence` 1 and no target: `stop`, and `set_mode` with
the spoken phrases' own `args.mode` (`command`, `dictation`, `default`, `listening`). A button
press is not an utterance, but the schema needs `utterance_id` and `snapshot_id` of at least 1,
so they carry the last utterance heard (1 before anything was said) and the latest snapshot;
`source` tells them apart from speech. `t_ms`, `t_start_ms` and `t_end_ms` are the press time.

## 10 Dec 2026: system keys, press_keys `times`, and `screen.snapshot.open_apps`

Field run of 10 Dec (14:12): "increase the volume", "turn on caps lock" and "increase the
brightness" had no way to run.

- **New `press_keys` key names:** `caps_lock`, `volume_up`, `volume_down`, `volume_mute`,
  `play_pause`, `next_track`, `previous_track`, `brightness_up`, `brightness_down`
  (`KeyWireNames`). Windows has no brightness key: Block 10 changes the built-in screen's
  brightness through WMI, 10% a press, and an external monitor reports failed.
- **`press_keys` `args.times`** (optional integer, 1 to 50): the chord's last key is tapped that
  many times while the others stay held ("volume up" x 25). Missing means once.
- **`screen.snapshot.open_apps`** (optional array of up to 12 app names, front first, no repeats):
  the apps with a visible window. Left out when the screen model does not list them. Block 6b
  shows them to the model; nothing else reads them.

## 10 Dec 2026 (Phase 2): `system_get`, `system_set`, `open` (additive, behind `slm.native_tools`)

Three new `intent.action` / `action.result` / undo enum values, after `redo`. Only Block 6b's
planner sends them, and only with `slm.native_tools: true` in understand.yaml (off by default),
so nothing on the wire changes while it is off.

- **`system_get`** `args.property`: `volume`, `mute`, `brightness`, `dark_mode`. No target.
- **`system_set`** `args.property` (as above, plus `media`), and `args.value` (absolute: `50`,
  `on`, `off`, `next`, `previous`, `play_pause`) or `args.change` (relative: `+10`, `-20`, `up`,
  `down`, `toggle`). Block 10 sets it in-process (Core Audio, WMI, the Personalize registry
  values plus a `WM_SETTINGCHANGE` "ImmersiveColorSet" broadcast, media keys), then reads it
  back: `done` only when the read-back agrees (a percent within 2), `failed` `not_changed`
  otherwise, `already` when it was already so. `state_before` / `state_after` are "40%", "on".
- **`open`** `args.uri` (an `ms-settings:` URI only; anything else is refused) and `args.name`,
  or `args.app` (then it runs as `open_app`). Part 2 looks the page up in
  data/settings-catalog.yaml. `done` when Settings is in front.
- **New say keys:** `system.value` {property, value} ("Volume is 50%"), `system.done`
  {property, value} (media), `failed.system` {property, problem}, `settings.opened` {name}.
  No new error codes.

## 10 Dec 2026 (Phase 3): `set_value`, `scroll_to`, control `landmark` / `state`, `minimized_apps` (additive, behind `slm.context_v2`)

All additive. Only Block 6b's planner sends the new actions, and only with `slm.context_v2: true`
in understand.yaml (off by default); the new snapshot fields are filled only when the host reads
the screen in detail, which it does only with the same switch on. With it off nothing on the
wire changes.

- **`set_value`** (after `open`) on a target: `args.value`, a number for a slider (RangeValue,
  clamped to its range) or text for a box (Value). Block 10 reads the value back: `done` when it
  matches, `failed` `not_changed` when it does not, `already` when it was so. A text value is
  `sensitive` and logged as a length only. A slider's undo is `set_value` with the old value.
- **`scroll_to`** (after `set_value`) on a target: brings it into view (ScrollItem). Not verified.
- **`screen.snapshot.controls[].landmark`** (optional): `title_bar`, `menu`, `navigation`,
  `content`, `dialog`. **`controls[].state`** (optional): "checked", "collapsed", "selected",
  "value=50", `value="Arial"` (never a password or a document's text).
- **`screen.snapshot.minimized_apps`** (optional, up to 12): the open apps that are minimised.
- **Control patterns:** `range_value` after `window`.
- **New say keys:** `value.set` {name, value}, `scroll.to` {name}. No new error codes.
- The planner's ui_toggle / ui_select / ui_expand / ui_invoke steps go out as the existing
  `toggle` (with `args.state`), `invoke`, `expand` / `collapse`.

## Phase 4 (11 Dec 2026): checks after every step, questions only for risky steps

All additive. Three new switches in data/understand.yaml, all off by default
(`$env:ASSISTANT_SWITCHES = "act.verify_retry,safety.confirm_risky_only,slm.route_settings"` for one run):

- **After-checks (always on; they only check and report).** A step that says done without checking
  itself is checked: type_text (the field's Value holds the text; not for passwords or fields with
  no Value pattern), press_keys that open a tab or window (ctrl+t, ctrl+n, ctrl+shift+t, ctrl+shift+n:
  the window in front, its title or the windows change), open_app (the new window is in front).
  With the switch off a failed check leaves the status as before and sets `verified: false`
  (`state_after` holds why); open_app only notes it.
- **`act.verify_retry`.** A failed check gets one more try on the other path (type_text: the Value
  pattern, only when none of the keys landed; open_app: brought to the front by its window), then
  the step fails: `status: failed`, `error: not_changed`, `verified: false`, `state_after` = why,
  say key **`failed.check`** `{action, name, why}`. Block 6b then stops the plan and says which step
  and why (no model repair). A failed type_text check always stops the plan (typing again could
  double the text). *Since 28 Dec 2026 type_text has no second try: writing the Value replaced all that was in the
  field, and none of the 8 tries on record helped. Words that do not show in the field are `status: done`,
  `verified: false`, and the plan goes on.*
- **`safety.confirm_risky_only`.** Block 9 no longer asks for every 6b plan: a step asks only for
  its own risk (risky control by risk_words, close_window, risky keys) or for unsure speech (the
  ask band is unchanged). Safe steps before the first risky one run; that one asks once
  (confirm.ask gains `plan_from`: the step it asks from; its intent's `plan_readback` reads back
  the rest) and the yes covers the rest of the plan. With it on and the plan streamed, a safe
  first step (open_app, switch_app, open, system_get/set, focus_field, scroll, ui_scroll_to,
  ui_expand, ui_select, window minimise/maximise/restore) heard at 0.85 or more starts while the
  rest decodes (intent arg `slm_early_start: true`).
- **`slm.route_settings`.** Words that name exactly one system_set property (with a set/turn/mute
  verb) or one Settings page (with open/show/go), in one step, are sent with that tool named
  (`tool_choice: {type: function, function: {name}}`, which OVMS 2026.5 enforces).
- **Plan endings.** `PlanNext.Say`: **`plan.done`** `{steps}` after the last step;
  **`plan.stopped`** `{step, of, what, why}` whenever a plan stops.
- **Not behind a switch (fixes):** BringToFront no longer taps Alt into a window that is already in
  front and lifts the foreground lock with a zero mouse move first (Alt only as a fallback): on
  Windows 26300 a lone Alt moved Notepad's focus to its File menu, so the editor was no longer the
  focused text field. The CATALOG line of a Settings page now says its controls are changed with
  ui_toggle / ui_set_value after it opens, and data/plan-examples.yaml has four page-then-control examples.

### Phase 4 on by default (10 Dec 2026, 22:09), text or command in a text field

- `act.verify_retry`, `safety.confirm_risky_only` and `slm.route_settings` are on by default
  (`$env:ASSISTANT_SWITCHES = "-act.verify_retry,-safety.confirm_risky_only,-slm.route_settings"` turns them off for one run).
- **Words in a text field (Block 5, not behind a switch).** A command verb first (after a request
  form: routing.request_openers "could you", "please" ... and request_closers "for me"), at most
  max_command_words, and ending at its object: an app, a control on screen (not the focused field),
  an object word (routing.object_words: tab, status bar, menu ...) or "this" / "it" right after the
  verb. routing.command_verbs gains shut, hide, show, toggle, turn, collapse, expand. "close the
  window before it rains" is now text (it was a command: a window word anywhere counted).
- **Intent arg `type_or_do: true`.** A request form with a command verb but no object at the end
  ("could you open the door to the garden"): routed as a command, and Block 9 asks first with
  confirm.ask `reason: "type_or_do"` (the bar adds: or say "type that" to type it). A 6b plan carries
  it on its first step.

## Clean-up (13 Dec 2026): the switches are gone

`act.verify_retry`, `safety.confirm_risky_only`, `slm.route_settings`, `slm.native_tools`,
`slm.context_v2` and `routing.commands_in_text_fields` are now simply how it works, and
`$env:ASSISTANT_SWITCHES` and `$env:ASSISTANT_SLM_RUNTIME` no longer exist. The sections above keep
the old names as history. No message changed; `confirm.ask` no longer has the reason `slm`, and
no intent carries `slm_continues` or `slm_mode: tool_calls`.

## Added: `feedback.session`, `feedback.utterance`, `feedback.action` (feedback experiment 1, 15 Dec 2026)

Three new message types, additive like `action.result`: nothing existing changes, and no other
block reads them. They are written only when `Assistant.Voice` runs with `--feedback`, and only to
`demo/output/feedback/<session>.jsonl` (git-ignored, like every `*.jsonl`). They carry the words
dictated, so they never go to the utterance log. Dictation mode only: command mode writes nothing,
and a password field is never written. Records in `Assistant.Contracts/FeedbackMessages.cs`.

| Message | When | Fields |
| --- | --- | --- |
| `feedback.session` | at start (`event: start`) and at end (`event: end`) | `session` (the run id the other logs use), `time` (wall clock), `red_below`, `yellow_below`, `recent_utterances`, `mark_hotkey` (understand.yaml `feedback:`) |
| `feedback.utterance` | one per dictation `type_text` Block 10 was given, heard in dictation mode | `utterance_id`, `intent_id`, `app` (`process`, `name`), `end_reason`, `confidence`; `heard[]` (`w`, `conf`, `is_last_word`); `typed_text` (args.text); `typed[]` (`text`, `heard[]` indices into heard, `conf` = the lowest of them, `doubt` none/yellow/red, `is_last_word`), null when the map could not be made; `dropped[]` (`text`, `kind` filler/repeat/self_correction/escape_word, `heard[]`): logged, never shown; `boosted_text`, `unboosted_text`, `unboosted_ms` (the decode of the same audio without hotwords, made in dictation with --feedback, and what it cost; null without one); `status` (Block 10's) |
| `feedback.action` | one per thing the tester does to one typed word | `utterance_id`, `intent_id` (one utterance can type more than one dictation), `word_index` (into that feedback.utterance's typed), `action` (selected, deleted, replaced, moved, marked_wrong, marked_right, text_moved, cleared), `before`, `after`, `doubt`, `conf`, `ms_since_typed`, `how` (panel, mark, edit, hotkey) |

Every field is written, nulls included, as in the rest of the contract.

`cleared` (added later on 15 Dec 2026, after the first live runs): a word that went with other
words in one edit, taking words of two or more dictations at once (select all, delete) or leaving
the field empty (a chat message sent). Before it, such words were logged `deleted` and counted as
corrections: one select-all delete made 21 "corrections" in a run where the tester fixed nothing.
Reports do not count cleared words as corrected.

`would_drop`, `would_drop_reason` on `feedback.utterance` (feedback round 2, 15 Dec 2026): with
`--feedback`, dictation that normal mode holds back (`unsure`: three words or more heard below
`thresholds.unsure_dictation_below`) or drops (`noise`: one or two words below
`thresholds.noise_dictation_below`) is typed so the tester sees it; these say so. `would_drop` is
false and `would_drop_reason` null for every other dictation. Optional in the schema, because logs
from before round 2 do not have them. The panel shows such a dictation in grey italics, and both
reports count words and corrections with and without them. Block 7 tags the `type_text` intent's
args with `would_drop` (the reason) only when `--feedback` sets `thresholds` TypeWouldDrop; intent
args are an open object, and without `--feedback` nothing changes.

Feedback round 3 (17 Dec 2026), on `feedback.action`:

- `cleared` is also used for a one-line field (an address bar, a search box, any single-line edit):
  its words are used up, not corrected, when Enter or a website empties it or puts an address in
  it, or when one change replaces the whole text. A field reading back as its own name or
  placeholder ("Address and search bar") counts as empty. A `cleared` after a `deleted` for the
  same word takes that correction back: the rest of the field went in the same go.
- `replaced_by_dictation`: a dictation of three words or fewer was typed over the word while it was
  still selected from the panel. Counts as a correction. `overwritten`: the same with a longer
  dictation. Does not count.
- A `replaced` that changes only the punctuation around the word ("Rahul." to "Rahul") is logged as
  before, but the reports do not count it as a correction.
- On such a dictation, Block 7's `type_text` intent has `over_selection: true` in its args (only with
  `--feedback`; args are an open object): Block 10 then types no space before it. With three words or
  fewer, `text` has the old word's punctuation instead of a full stop of its own.
- `by_utterance_id`: for those two, the dictation that was typed over the word; null otherwise.
  Optional in the schema, because earlier logs do not have it.

And on `feedback.utterance`, all optional (earlier logs do not have them) and null when not known:

- `audio_ms`: the audio decoded. `audio_before_ms`, `audio_after_ms`: how much of it is before the
  start and after the end of speech.
- `audio_limit_ms` (20000), `audio_pause_limit_ms` (15000): Block 2's length limits in force. It cuts
  at the first pause of 200 ms after the second, and at the first wherever it is.
- `audio_carried_out_ms`, `audio_carried_in_ms`: with `--feedback`, a dictation cut at the limit
  inside a sentence is cut at the last end of a sentence instead. The audio after it goes out
  of that dictation and into the next. 0 when nothing was moved.

And on `feedback.session`: `extra_hotwords`, whether `hotwords.extra` in understand.yaml was among
Block 4's hotwords (`--extra-hotwords`). Optional in the schema, because earlier logs do not have it.

## Added: vision lane (gesture control, 18 Dec 2026)

Additive, like the feedback messages: nothing existing changes, and without `--gesture` none of
it is written or sent. Records in `Assistant.Contracts/VisionMessages.cs`; the lane is
`src/Assistant.Vision.Core` (pure) and `src/Assistant.Vision` (Windows).

**Two new `intent.source` values.** Gestures and pointing are intents on Block 8 like speech, so
Blocks 9 and 10 judge and run them as they do spoken ones.

| Value | Meaning |
| --- | --- |
| `speech+pointer` | "click this", "scroll here" said while pointing (the mouse with `--gesture=mouse`; the head pointer or the mouse, whichever moved last, with `--gesture`) |
| `vision.gesture` | a face or hand gesture, or a dwell click (`--gesture`, `--gesture=all`) |

**Four new message types**, written only to `demo/output/vision/<session>.jsonl` (git-ignored like
every `*.jsonl`). Numbers, control names and gesture ids only: never a camera image, a face image
or a face embedding.

| Message | When | Fields |
| --- | --- | --- |
| `vision.session` | at start, at end, and at each change of setting (`event`: start, end, change) | `flag` (mouse, face, all), `record`, `camera_on`, `gestures_on`, `pointer_on`, `dwell_on`, `camera` (`name`, `mode` shared/exclusive, `width`, `height`, `fps`, or null), `devices` (model name to NPU/GPU/CPU), `settings` (understand.yaml `gesture:` in force), `clock_offset_ms` (the audio clock minus the app clock; null when not measured), `why` (what made a change: `voice: camera_off`, `hotkey`, `idle`) |
| `vision.stats` | every `gesture.stats_every_s` (5 s) | `fps`, `frames`, `dropped`, `ms_per_model`, `cpu_percent` (this process, percent of the machine), `frame_to_cursor_p50_ms`, `frame_to_cursor_p95_ms`, `step_down` (0-3, Step 9) |
| `vision.gesture` | a gesture held long enough | `gesture` (its gestures.yaml id), `peak`, `held_ms`, `outcome` (fired, suppressed), `reason` (speaking, no_face, two_faces, face_turned_away, gestures_off, no_target, refractory, no_hand, risky_question, no_question, not_calibrated, pointer_paused; null when fired), `action`, `intent_id` |
| `vision.deixis` | one per "this" or "here" resolved | `utterance_id`, `word`, `word_start_ms`, `word_end_ms`, `from_ms`, `to_ms` (the pointer window), `samples`, `pointer_source` (mouse, head), `candidates[]` (`name`, `control_type`, `share`), `choice` (control, point, ask, none), `choice_name`, `point` ([x, y]), `why` (majority, no_majority, nothing_named, no_samples, median), `intent_id` (optional) |

The vision log also gets a copy of every `intent` and `action.result` whose source is
`speech+pointer` or `vision.gesture`, as the other logs have them.

**Part 2 and Block 6b.** understand.yaml has a `gesture:` section (the lane's numbers); Part 2's
loader accepts it and ignores it. The vision voice commands (data/gestures.yaml `voice_commands`:
camera on/off, gestures on/off, pointer on/off, recenter, calibrate, dwell on/off) said alone never
reach Part 2: with `--gesture` the lane does them; without it Block 11 says "Gestures are off. Start
with --gesture." and the utterance log line has `vision_command` (the id) and `gesture_off: true`.
With `--gesture` the phrases are also in `SlmEscalation.ExcludedPhrases`, so Block 6b never gets
them (empty without the flag). No phrase is also a commands.yaml phrase (a test checks).

**Step 2: six new `intent.action` values** (and in `action.result.action` and `undo.action`), all
from pointing. Every one carries `args.x`, `args.y` (physical screen pixels) except `describe`;
pointing intents also carry `args.deixis` (the verb id: click, double_click, right_click, open,
select, what_is, close, click_here, scroll_down_here, scroll_up_here, drag), `args.words` (the
pointing words said), `args.share` (the winner's share of the samples, when a control was chosen)
and `args.exact_phrase: true`, so Block 9 judges them as an exact spoken command (bands 0.50/0.30)
and a risky name always asks.

| Action | Args | Done by |
| --- | --- | --- |
| `click_point` | `x`, `y`, `button` (left, right, middle), `clicks` (1, 2) | SendInput at the point; verified when the focus, the window in front or the window count changes |
| `scroll_point` | `x`, `y`, `direction` (down, up), `amount` (notches) | the wheel at the point |
| `pointer_down` | `x`, `y`, `button` | button down at the point (a drag starts) |
| `pointer_move` | `x`, `y` | the pointer moves there, button held |
| `pointer_up` | `x`, `y`, `button` | button up there (the drag ends); says `drag.done` |
| `describe` | `kind` (the type in words: button, menu item, tab) | nothing on screen: says `pointer.describe` |

A point on this process's own windows (the bar, the overlay) is never clicked. Block 9:
`click_point` and `pointer_down` on a target named in the risk list ask first, as `invoke` does;
so does a `toggle` whose source is `speech+pointer` or `vision.gesture` (a spoken toggle is as
before). Without `--gesture` none of these intents is ever made.

**`close_window` gets two optional args** for "close that": `point` ([x, y]) and `scope` (tab,
window). With `point` and scope tab, the tab under the point gets a middle click; with scope
window, the window under the point closes (the one in front as before, one behind by WM_CLOSE).
Without `point`, close_window is exactly as before. It still always asks first.

**Two new say keys:** `pointer.describe` {`name`, `control_type`, `kind`} ("That is the Bold
button.") and `drag.done` {`name`}.

**Pointing phrases** (data/gestures.yaml `deixis:`) said alone are taken by the vision lane before
Part 2, with `--gesture` only. Three of them are also commands.yaml phrases and change meaning
with the flag: "click that" and "click here" (Part 2's click_short, which clicked nothing) and
"close that" (Part 2's close_window on the window in front; with the flag, what the pointer is
on). A test checks no other phrase is taken. The utterance log line gets `deixis` (the verb id)
and each pointing word a `vision.deixis` line.

**Step 3 (camera and models)** adds no message and no field. `vision.session` now fills `camera`
(`name` is the configured name, "front", never the device's) and `devices` (model file name to NPU,
GPU or CPU), and writes a `change` line when the camera opens, closes or fails (`why`: `camera
opened (start)`, `camera closed (voice: camera_off)`, `camera failed`). `vision.stats` now has real
`fps`, `frames`, `dropped` and `ms_per_model`; `frame_to_cursor_*` stay null until the head pointer
moves the cursor (Step 4). New setting: `gesture.models.face_recount_frames` (15): while a face is
followed, the face detector still runs every this many frames to count the faces in view. Models and
their licences: docs/models.md.

**Step 4 (head pointer)** adds no message and no field. A dwell click (off by default; "dwell on")
is a `click_point` intent with `source: vision.gesture`, `confidence` 0.95, the snapped control as
`target` (`control_id` null) and `args.gesture: "dwell"` next to `x`, `y`, `button`, `clicks`; it
goes through Block 8, 9 and 10 like the spoken "click this", and its `vision.gesture` line has
`gesture: "dwell"`, `action: "click_point"` and the intent id. `vision.stats` now fills
`frame_to_cursor_p50_ms` and `frame_to_cursor_p95_ms`. `vision.session` `change` lines get `why`
`calibrated` or `calibration failed`. The calibration profile (head ranges in degrees, later the
gesture ranges) is stored in `%LOCALAPPDATA%\VoiceAccess\vision-profile.dat`, numbers only,
encrypted with DPAPI for the Windows user. New settings: `gesture.pointer.mouse_yield_ms` (1000:
after the mouse moves by hand the head leaves the cursor alone this long), `gesture.pointer.label_ms`
(600), `gesture.calibration.settle_ms` (800), `default_yaw_range_deg` (15),
`default_pitch_range_deg` (10, the ranges before calibration) and `min_range_deg` (4). The console
command `vision <command>` takes a vision command typed as said ("vision calibrate").

**Step 5 (face gestures)** adds no message, field or action. A face gesture that fires is an intent
with `source: vision.gesture`, `args.gesture` its id (gestures.yaml `face_gestures`) and `confidence`
from 0.85 (peak at enter) to 1.0 (peak at the user's fullest): `click_point` (raise_eyebrows: left,
mouth_left: right, mouth_right: two clicks) at the snapped control's centre (`target` it, with
`control_id` null) or the pointer; `scroll_point` (tilt_right: down, tilt_left: up, `amount` 2, again
every 400 ms while held) at the pointer; `set_mode` `{mode: listening}` (smile; then the microphone is
open for one utterance). open_mouth makes no intent: it pauses or resumes the head pointer, and
`vision.session` writes a `change` line (`why`: `gesture: open_mouth`). Every gesture held long enough
writes a `vision.gesture` line: `fired` with the intent id, or `suppressed` with `reason` (speaking,
no_face, two_faces, face_turned_away, gestures_off, no_target, refractory, not_calibrated,
pointer_paused). New `change` whys: `gestures calibrated`, `gesture calibration failed`. The profile's
`gestures` now holds each gesture's calibrated neutral and maximum. New settings in
`gesture.face`: `hold_ms` (one per gesture: 400, 500, 500, 600, 700, 500, 500), `scroll_every_ms`
(400), `scroll_notches` (2), `listen_wait_ms` (8000); in `gesture.calibration`: `gesture_rest_ms`
(1200), `gesture_make_ms` (1800). docs/requests-for-voicepc.md asks the VoicePc code for a
one-utterance activation (the smile now borrows hands-free).

**Step 6 (hand gestures, `--gesture=all`)** adds no message, field or action. Open palm (400 ms)
is a `stop` intent (`source: vision.gesture`, `args.gesture: open_palm`) put on Block 8 at once, as
the bar's stop button is. A short pinch (150-600 ms, released) is a `click_point`; a long one
(600 ms) is `pointer_down` (left) at the snapped control or the pointer, the head then moves the
cursor with the button down, and opening the pinch (or the hand leaving the frame, the camera
closing, the app ending) is `pointer_up` at the pointer; all `args.gesture: pinch`. Thumbs up and
down (500 ms) make no intent: they answer Block 9's question as the bar's Yes and No do. A thumbs
up does not answer a question asked for `risky_control` or `risky_keys` (or of an unknown reason):
the bar says "Say yes for this one." and the `vision.gesture` line is suppressed with
`risky_question`; with no question waiting it is `no_question`. (Step 10 corrected this: Step 6 also
refused `close_window`, which the brief lets a thumbs up answer.) Hand gestures are not held back
by speech; they need a face (`no_face`) and a hand that stays in the frame (`no_hand`). New setting:
`gesture.hands.hold_ms` (open_palm 400, thumbs_up 500, thumbs_down 500).

**Step 7 (the head pointer in the pointing history)** adds nothing to the contract. With the camera
on, each pointer sample (60 a second) is the head's while the cursor is where the head pointer put
it and the pointer is on (its control is the one the pointer snapped to), and the mouse's otherwise.
"click this" and the other pointing phrases use the samples of whichever had moved last by the end
of the word; `vision.deixis` `pointer_source` says which (`head` or `mouse`). A source "moved" when
its sample is not where its own last sample was, so a still mouse sampled between head moves does
not take over.

**Step 8 (recording and replay)** adds one message, `vision.frame` (schema in
`contract/contract.schema.json`), written only with `--gesture-record`, to its own file,
`demo/output/vision/<session>-stream.jsonl`, one line per camera frame (with `--gesture=mouse`, per
pointer sample, `face` and `hand` null): `t_ms` (the frame's capture time), `session`, `frame` (from
1), `face` (`presence`, `faces`, `yaw`, `pitch`, `roll`, `turned`, the 52 `blendshapes`) or null,
`hand` (`presence`, `right`, `gesture` as the class number 0-7, `score`, the 8 `scores`, `pinch`) or
null, `speaking`, `gestures_on`, `pointer_on`, `calibrating`, `cursor` ([x, y]) and, on the first
frame and when calibration changes them, `ranges` (gesture id to [neutral, max]). Numbers only:
never an image, never landmarks (no face shape), no words. `VisionReplay` runs a stream through the
face and hand gesture machines again; `tests/vision-fixtures/` holds recorded streams and
`expected-events.jsonl` (empty at first) their events, which a test checks.

**Step 9 (measuring and stepping down)** adds optional fields to `vision.stats`: `jitter_px` (the
head pointer's jitter at rest, px, median of the still seconds), `decode_slowdown_ms` (Parakeet's
decode with the camera on minus the camera-off line, median of the last 8 utterances),
`skipped` (frames left out on purpose at step-down 1 while someone speaks), and
`camera_delay_p50_ms` / `camera_delay_p95_ms` (from the camera taking a frame to the frame reaching
the lane: the camera's and Windows' share of frame-to-cursor). `step_down` now carries the level (0-3)
instead of always 0. One new `vision.gesture` reason, `user_input`: the user's own key, mouse button
or mouse move in the last `face.quiet_after_input_ms` (1000) or `hands.quiet_after_input_ms` (1500).
`--no-act` now holds gesture actions back as it does speech: no intent is published. New settings:
`performance.decode_base_ms` (240), `decode_ms_per_audio_s` (100), `decode_window` (8),
`step_up_after_s` (60), `jitter_rest_px` (25), and the two `quiet_after_input_ms`. Measurements:
`docs/vision-measurements.md`.

**Step 10 (demo script and README)** adds nothing to the contract. `demo/vision-demo.md` has the 24
demo cases with the log line to check for each; the README has a "Gesture control" section. Two
corrections to earlier steps came with it: a thumbs up now answers a `close_window` question (the
brief's rule; Step 6 refused it), and calibration starts by itself on the first run with the camera
(no saved profile; `vision.session` change `first run: calibrate`), as the brief's Step 4 says. A
head calibration that does not work still goes on to the face gestures, and the profile saved then
does not count as calibrated (`HeadProfile.HeadCalibrated`: only one with a date).

**21 Dec 2026, `--gesture=hands`** (hand gestures first, the head pointer off): `vision.session.flag`
gets a fourth value, `hands`, and `vision.frame` an optional `faces_seen` (integer, 0 or more:
faces the face detector saw at its last check; left out in the other modes). With `--gesture=hands`
the camera runs the face detector (every `hands.face_check_ms`, 500) and the hand models only: no
face mesh, no blendshapes, no head pointer, no calibration, no face gestures, no dwell. `face` is
then null in `vision.frame` and `faces_seen` says whether someone is there (hand gestures need a
face; none for `camera.idle_off_minutes` turns the camera off). Hand gestures act at the mouse
cursor, on the control under it when one is known. No new intent action. New setting:
`hands.face_check_ms` (500).

**21 Dec 2026, touchpad gestures (`--gesture=hands`)**: no schema change. Two fingers up and moved make
`scroll_point` intents at the mouse pointer (`args.gesture`: `two_finger_scroll`, `amount` in wheel notches,
sent at most every `hands.scroll_every_ms`); a three-finger swipe makes a `press_keys` intent (`keys`
`["alt","tab"]`, `["alt","shift","tab"]`, `["win","tab"]` or `["win","d"]`, `args.gesture`:
`three_finger_swipe`), both `source: vision.gesture`, confidence 0.95; none of the chords is a risky one.
`vision.gesture` lines name them `two_finger_scroll` (action `scroll_up` / `scroll_down`) and
`three_finger_swipe` (`next_app`, `previous_app`, `task_view`, `show_desktop`); `peak` is how far the hand
moved, in palm sizes. With `--gesture=hands` the pinch is off (`hands.pinch_with_mouse`, false). New settings
under `gesture.hands`: `pinch_with_mouse`, `seen_hold_ms`, `finger_up_ratio`, `engage_ms`, `scroll_step`,
`scroll_every_ms`, `scroll_natural`, `swipe_distance`, `swipe_ms`, `camera_mirrored`.

**21 Dec 2026, the first touchpad test**: `vision.frame.hand` gets two optional fields, `fingers` (four
numbers: for index, middle, ring and little finger, the tip's distance from the wrist over the middle
joint's; straight about 1.35, bent under 1.1) and `palm` ([x, y, size] in image pixels), so a recorded
run shows why a pose was or was not read. Still no image, no landmarks. New setting
`hands.face_grace_ms` (3000): with `--gesture=hands` a face seen that recently counts, as the raised hand
often hides the face from the face detector (two thumbs-ups were held back as `no_face` in the test).

**21 Dec 2026, tuned on the first recording** (no schema change): at 30 frames a second a quick swipe
blurs and the hand model loses the hand, so a three-finger pose that vanishes right after a fast move
is a swipe ("flick": `hands.flick_min` 0.15 palm sizes in the last `hands.flick_ms` 250, ending at
`hands.flick_speed` 1.2 palm sizes a second; never down, which is a hand put down). Three fingers no
longer need the little finger down. Moves are measured in pixels over a slowly followed palm size (a
blur or a hand coming closer had looked like a move). New defaults: `engage_ms` 120,
`scroll_step` 0.05, `swipe_distance` 0.5, `swipe_ms` 400. `VisionReplay.Touchpad` replays a
recorded stream through the touchpad gestures.

**21 Dec 2026, no face needed with `--gesture=hands`** (no schema change): in the second recorded run
the user sat back to make room for the hand, and the short-range face detector found no face for 60 s
of 65; 8 of 12 hand gestures were held back as `no_face`. With `--gesture=hands` gestures no longer
need a face unless `hands.need_face: true` (then `hands.face_grace_ms` applies as before). A hand in
view also keeps the camera from idling.

**21 Dec 2026, `--gesture-window`** (no schema change, nothing logged): a live view for testing, at the
user's request: the camera's picture (mirrored), the hand's 21 points drawn on it (fingers read as up in
green), the four finger numbers, what the gestures make of the hand and the last gesture. The picture
is copied in memory from the frame before it goes back to the camera and drawn on screen only: never
written to disk, never sent anywhere, and the window is left out of screenshots and screen sharing
(`WDA_EXCLUDEFROMCAPTURE`). Off unless the flag is given; needs a camera mode.

**21 Dec 2026, touchpad gestures, second version** (after the user's two recorded runs). Two fingers
now scroll by where they point: up (within `hands.scroll_angle` 35 degrees) scrolls up, down scrolls
down, again and again while held (`scroll_start_ms` 250, `scroll_every_ms` 180, `scroll_fast_every_ms`
70 after `scroll_fast_after_ms` 1500); the stroke-based scroll and `scroll_step` / `scroll_natural` are
gone. Three fingers swiped right / left: `next_tab` / `previous_tab` (Ctrl+Tab / Ctrl+Shift+Tab; were
`next_app` / `previous_app`, Alt+Tab). Four fingers (new `FingerPose.Four`) swiped up / down:
`task_view` / `show_desktop`, gesture `four_finger_swipe` (new name). A swipe is measured from where
the hand rested (`swipe_still_range` 0.1 palm for `swipe_still_ms` 200), `swipe_distance` 0.4 within
`swipe_ms` 800, `swipe_dominance` 1.5; the opposite swipe within `swipe_reverse_ms` 1000 is logged as
suppressed `refractory` (a return stroke). A new pose counts after `pose_confirm_ms` 100 (in fast
moves the ring finger was misread for 1-2 frames, which had ended the pose). `flick_ms` is gone;
`flick_min` 0.2 from the rest point. With `--gesture=hands` the open palm is no longer a stop.
`vision.frame.hand` gets an optional `angle` (degrees, where index and middle point). `vision.stats`
gets optional `frame_work_p95_ms`, `frame_work_max_ms` and `longest_gap_ms`: in the second run the
frame thread, below normal priority, was starved for 4-12 s at a time while hands-free speech, OCR
and screen reads kept the CPU busy; it now runs at normal priority. The lane's console lines go
through a queue (the frame thread never waits on the console), scroll intents go one at a time
(notches that come meanwhile are sent together), and the live window redraws by window message (a
thread message is lost while the window is moved). `VisionStream.Read` leaves out a cut-off last line.

**21 Dec 2026, after the user's third run** (no schema change): `hands.swipe_reverse_ms` 2000 (was
1000; holding three fingers for 34 s and moving back and forth, the way back came 1.4-1.7 s after a
swipe and fired the other way), and new `hands.swipe_up_down_fingers` 3: up / down swipes take three
or four fingers (a raised little finger read 1.10-1.25, under `finger_up_ratio`, so four fingers
mostly read as three and Task View never fired). The run itself had no lag: 28-30 frames a second,
longest wait between frames 103 ms, gestures done 79 ms after they were made (p50).

**21 Dec 2026, touchpad gestures, third version (the user's layout).** vision.frame `hand.thumb`
(optional, [out, angle]: how far the thumb is out, palm lengths, and which way it points, degrees;
numbers only). Two fingers pointing right / left: the next tab / the tab before (gesture
`two_finger_point`, press_keys ctrl+tab / ctrl+shift+tab, after `hands.tab_hold_ms` 800, again every
`hands.tab_repeat_ms` 1000). Three fingers swiped right / left: the next app / the app before
(`three_finger_swipe`, alt+tab / alt+shift+tab). Four fingers held still straight up: Task View;
pointing down: the desktop (`four_finger_point`, win+tab / win+d, after `hands.four_hold_ms` 800,
once a hold). The thumb out, the four fingers folded, pointing left / right: back / forward
(`thumb_point`, alt+left / alt+right, after `hands.thumb_hold_ms` 800, once a hold;
`hands.thumb_out_ratio` 0.8). `hands.scroll_angle` is now `hands.point_angle` (35, every pointing);
`hands.swipe_up_down_fingers` is gone (no swipes up or down any more). None of the chords is risky.

**21 Dec 2026, after the user's fourth run** (no schema change; new `gesture.hands` settings). Four
fingers and the thumb fire once a hold, and again only after the hand has left the hold
`hands.hold_again_ms` 500 (the thumb read out of its zone for 0.3 s went back twice; after Task
View, 26 s of three-finger swipes never ended the hold, so four fingers again did nothing). Four
fingers pointing down count when every finger reads `hands.four_down_min_ratio` 1.05 and on
average `hands.four_down_mean_ratio` 1.15 (they read 1.05-1.25: the desktop took 10 s). No swipe
while the fingers point more than `hands.swipe_max_angle` 110 degrees from up (a hand turning over
moved its palm sideways: the app before).

**21 Dec 2026, after the user's fifth run** (15:00). vision.frame `hand.index_angle` (optional,
degrees: which way the index finger alone points; numbers only). One finger (the index alone)
pointing up / down scrolls as two fingers do (`two_finger_scroll`, `hands.one_finger` true); one
finger sideways does nothing, and tabs need two fingers. The thumb points left / right from
`hands.thumb_angle` 45 degrees off up or down (was 55: sideways thumbs read 45-72, thumbs up 17-39).
Four-finger holds within `hands.four_angle` 40 degrees (a right hand rests at -51 at the end of a
pivoting swipe, its little finger up). A hold fires only when made in 70% of its last frames (a thumb
half out went forward). App swipes take three fingers, not four held up (a Task View hold that
drifted or dropped away switched apps); `hands.swipe_distance` 0.35 (strokes of 0.35-0.45). A quick
swipe ends where the three fingers were first lost (a hand closing flickers through poses while it
moves). Replayed on the 14:13, 14:48 and 15:00 runs. The 15:09 run had no hand gestures: it ran
with a bare `--gesture` (face mode).

**21 Dec 2026, the head pointer and hand gestures together** (no schema change). `--gesture=all` now has the
touchpad gestures of `--gesture=hands` (vision.gesture `two_finger_scroll`, `two_finger_point`, `three_finger_swipe`,
`four_finger_point`, `thumb_point`), at the pointer the head moves, in place of the pinch and the open palm's stop
(the pinch only with `hands.pinch_with_mouse`). A new face gesture outside gestures.yaml, not calibrated:
vision.gesture `double_blink`, action `click`, as `raise_eyebrows` (an intent `click_point` on the snapped control,
or at a still pointer; confidence 0.95), held back for the same reasons. Settings in `gesture.face.double_blink`
(`enabled`, `rise`, `min`, `open_rise`, `max_closed_ms`, `max_gap_ms`, `baseline_ms`). Replay gives it too.
The same day plain `--gesture` became `--gesture=all` (vision.session `flag` `"all"`); face-only is now
`--gesture=face` (`flag` `"face"`, as before). Also a new hand gesture: vision.gesture `finger_wag`, action
`scroll_up` / `scroll_down` (the index finger wagged; an intent `scroll_point` of one notch a stroke), settings
`gesture.hands.wag`, `wag_min_deg`, `wag_turns`, `wag_window_ms`, `wag_min_ratio`, `wag_up_max_deg`, `wag_down_min_deg`.
Copy and paste: vision.gesture `rock_sign` (action `copy`) and `call_sign` (action `paste`), each a `press_keys` intent
(`["ctrl","c"]`, `["ctrl","v"]`). Zoom: vision.gesture `pinch_zoom` (actions `zoom_in`, `zoom_out`), a `scroll_point`
intent with a new optional arg `modifier: "ctrl"` (Block 10 holds Ctrl for the wheel; direction up: in); held back as
`no_target` where the window in front is not in `gesture.hands.zoom_apps`. Settings `copy_paste`, `copy_hold_ms`,
`paste_hold_ms`, `zoom`, `zoom_thumb_out`, `zoom_arm_ms`, `zoom_step`, `zoom_apps`.

**22 Dec 2026, two fingers held up or down** (no schema change). vision.gesture `two_finger_point` has two more actions,
`page_top` and `page_end`: a `press_keys` intent (`["ctrl","home"]`, `["ctrl","end"]`), once a hold of
`gesture.hands.page_hold_ms` (0: two fingers scroll, as before). `two_finger_scroll` keeps its name; one finger makes it now.

**22 Dec 2026, volume and mute by hand** (no schema change). vision.gesture `thumbs_up` / `thumbs_down` have a second
action each, `volume_up` / `volume_down`, when no question is open: a `system_set` intent (`property: "volume"`,
`change: "+2"` / `"-2"`), repeated while held. `little_finger` (action `mute`) is a `system_set` intent (`property: "mute"`,
`change: "toggle"`). A thumb that may not answer is logged held back: `refractory` with a question open (shown before it),
`no_question` without one. `system_set` on the volume with a `change` downwards no longer unmutes (a spoken "quieter" too);
a `value` or a change upwards does, as before. Settings `gesture.hands.volume`, `volume_start_ms`, `volume_every_ms`,
`volume_step`, `volume_after_question_ms`, `mute_hold_ms`.

## Open windows for the short planner (19 Dec 2026)

- **`screen.snapshot.open_windows`** (optional array of up to 10, the window in front first):
  `{app, title, minimized?}`, the title without the app's name and at most 40 characters. Left out
  when the screen model does not list them. Only Block 6b's short planner reads it.
- **`open_windows[].recent`** (optional, 1 or more): 1 for the window that was used or hidden last
  before the one in front, 2 for the one before it. Left out when it is not known to have been used.
- `open_apps` and `minimized_apps` now name packaged apps (Calculator, Settings) by their window
  titles; before they could all read "Application Frame Host".
- **`args.window`** on `switch_app` and `open_app` (28 Dec 2026, optional): the title of the window meant, as in
  `open_windows`. Block 10 looks for it among the app's own windows first, then by the start of the title, by a part of
  it, and by its letters alone ("(1) Inbox" is "(2) Inbox" by now). When it is gone, `app_not_found`: no other window
  comes to the front and nothing is started. The grammar gives it too: commands.yaml has a **`<window>`** slot, words
  of the title of something open.

## Dictation into apps (20 Dec 2026)

- New say key **`typed.to_clipboard`** `{chars}`: type_text was blocked (error `target_gone`) because the
  desktop or the taskbar is in front; the words are on the clipboard. No message shape changed.
- type_text no longer fails with `focus_changed` at once: the window the words were spoken at is
  brought back first, and the error comes only when that does not work (understand.yaml `dictation.return_to_app`).

## "Scratch that" and "undo" take away only their own text (25 Dec 2026)

- New say keys, all with no args, on a result with status `blocked` and error `nothing_to_delete`:
  **`failed.not_before_cursor`** (what Block 10 typed does not stand right before the cursor of the same box any
  more), **`failed.cant_read_box`** (the box does not say what stands in it) and **`failed.nothing_to_undo`** (`undo`
  in a text whose last change was not Block 10's own). No message shape changed.
- `delete` of the last dictation selects that text and presses Backspace once; it was once for each character.
  Refused, it is `blocked` and no longer `failed`: nothing was pressed, and it can be said again.
- `undo` in a text takes back only what Block 10 did last there: text it typed (`deleted.dictation`), or anything else
  with Ctrl+Z when the text around the cursor is still as Block 10 left it (`undo.done`). Where no text can be, as in a
  list of files, it is Ctrl+Z as before.

## Same-named controls and clicks that change nothing (23 Dec 2026)

Abhinav's (9509e96), taken over on 28 Dec 2026 without the listing of same-named controls: here that is ours of 25 Dec.

- **`clarify` args.options** can hold more than two: every control with a name the question offers. When they all
  share one name the question reads "Which Delete? There are 5: say a number."
- **`action.result.verified`** of a click is also true when the window's picture changed (`act.check_picture`),
  not only when the window or the focus did.
- **`plan.done`** has an optional **`unchanged: true`**: the last step was a click and nothing on the screen changed.

## Plans: the right field, a web search in one step, pause and continue (23 Dec 2026)

- **`type_text` args.into** `{name, control_type, rect, alone}` (optional; understand.yaml `act.check_field`): the text
  field the plan clicked before it. Block 10 types only when that field has the cursor. New error
  **`field_not_focused`** (failed): something else has it, and nothing was typed. Dictation never carries it.
- **`open` args.web** `{web, new_tab, app?}` (optional; `act.one_step_search`): the browser, a new tab (or Ctrl+L), the
  words and Enter in one intent. New say key **`web.searched`** `{text}`. `args.plan_together` is how many steps of the
  plan the intent does. Fails with `field_not_focused` when the address bar does not take the cursor; Part 2 then sends the
  plan's own steps one by one.
- **Pause** (`act.pause_plans`): no message changed. "pause" and taking the mouse keep the rest of a plan; "continue" sends
  its next step with a new intent_id, after a `switch_app` (args.plan_going_back) when another app is in front.

## Everyday commands without the model (29 Dec 2026)

- **`scroll` args.amount** is in twentieths of what the window shows, 1 to 200; none means half of it. Before, it was
  that many small steps, 40 pixels each in Chrome. New **args.to_end** `true`: all the way in that direction.
- **`switch_app` args.or_open** `true` (the grammar's "switch to <app>"): an app without a window is opened.
- **`open_app` and `switch_app` args.app** can be one of the user's folders ("downloads", "documents", "pictures",
  "music", "videos", "desktop", "recycle bin", "this pc"): it opens in File Explorer, and its window counts as the app's.
- **`press_keys`**: new key names **`plus`** and **`minus`** (the number pad's), **`period`**, **`comma`** and **`slash`**. `win+l` locks the PC and is always asked
  about, for nobody can unlock it by voice.
- **`system_get` args.property** can also be **`battery`**, **`time`** and **`date`**, with `system.value` as the answer.
  The bar shows the value; before, it showed only that something had been read.
- **`type_text`** of text the model wrote, where nothing on the screen takes text (the desktop, File Explorer, a web page
  that is no document): `open_app` Notepad and `press_keys` Ctrl+N come first, as steps of the same plan.
- **commands.yaml**: `hidden: true` on a command that is understood but not listed in the help.
- **`copy`** in a console is Ctrl+Shift+C (the old console window: Ctrl+Insert). Ctrl+C with nothing selected ends the
  program that runs there.
- **`type_text` args.text** ends without a full stop of our own, and begins without a capital, where the field takes an
  address or what to look for; names (of a file, a subject line) keep their capital.

Inside Part 2 only, none of it in the messages:

- A plan can come from the words alone (`as_said`, model "none"). Its steps can be **commands of the grammar kept as words**
  (`as_said` with `words`), and later parts of a sentence carry their words too (`words`, `part_steps`): both are read again when
  their turn comes, on the screen as it is then. `slm_step` can therefore be `as_said`.
- A `click` step with **`row`** takes the one row of a list that begins with the name ("Asha Rao See you at six 9:12").
- **`SlmEscalation.StillToCome(result, screen)`** says how long the voice app may go on looking for what the next step
  needs, after an app, a page or a dialog was opened: `LateWindow` looks every 0.4 s, for 10 s at most.
- A name that means the opposite of what was said ("Increase font size" for "decrease font size"), or has another number,
  is never taken for it (`Contrary`).
