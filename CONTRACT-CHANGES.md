# Contract changes pending agreement

Additions Part 2 makes or proposes on top of contract v1. **The version stays 1**: nothing here
renames or removes a field, and every message still validates against `contract/contract.schema.json`.
The one change to the contract files is the new `action.result` message (below): one more message
type, nothing existing touched. Agree these with the contract partner before v2;
see also the v2 proposal doc (changes C1-C10, decisions D1-D6).

## In use now (inside v1's open `intent.args`)

| Addition | Where | Why |
| --- | --- | --- |
| `reason: "no_control_match"` | kind none from a `<control>` phrase | Every command kind none now says why; block 6b branches on it. |
| `reason: "slm_invalid"` | kind none after block 6b | The SLM answered, but validation rejected it (not a number, a number not on the menu, no app name for an app item). `args.slm_rejected` says what. |
| `reason: "slm_unavailable"` | kind none after block 6b | The SLM timed out (slm.timeout_ms) or the service died mid-call. |
| `reason: "slm_not_a_command"` | kind none after block 6b | The SLM answered 0: the words are not a request to the computer. Silent: nothing for the user. |
| `reason: "slm_not_confident"` | kind none after block 6b | The SLM picked a menu item, but the server's probability for it is below `slm.min_answer_confidence`. Silent. |
| `reason: "slm_other_app"` | kind none after block 6b | The words name an app other than the focused one ("click send on whatsapp" in Outlook): the menu only holds this screen's controls, so the pick would act on the wrong app. `args.slm_rejected` names the app. A pick that opens or switches to that app passes. |
| `reason: "slm_plan_needs_v2"` + `args.steps` | kind none after block 6b | A valid 2-3 step plan. v1 has no `kind: "plan"`, so it travels as kind none with the validated steps; Part 4 can ignore it until v2. Not emitted now: the model answers with one menu number, which cannot express a plan. |
| `args.grammar_reason` | kind none after block 6b | The grammar's own reason, kept when 6b replaces `reason`. |
| `args.source: "slm"`, `args.slm_latency_ms`, `args.model` | every intent block 6b touched | Shows which intents came from the model, how long it took, and which model. |
| `args.heard`, `args.matched_phrase`, `args.reason` | every command kind none | Already in use since the command-mode work; listed here for completeness. |
| `reason: "needs_v2_action"` + `args.v2_action` (+ `args.amount`) | kind none from Block 6 | A short form ported from the partner's Block 5 whose action v1 does not have: "forward" (`go_forward`), "louder" / "quieter" (`volume_up` / `volume_down`), "click", "click here", "click that" (`click_pointer`), a bare number (`click_number`, with `amount`). Command mode only; never sent to 6b. Becomes a command once v2 adds the action. |
| `set_mode` with `args.mode: "default"` | "default mode", "auto mode" | Drops a spoken "command mode" / "dictation mode", so focus decides again. Block 11 says `mode.changed {mode: "default"}`. |
| Several `mode.decision` + `intent` per utterance in command mode | "open notepad and switch to word" | Chained commands (ported from the partner's Block 5): one pair per command, in order, same `utterance_id`, as the pause rule already does while dictating. No new field. |
| `args.recovery`, `args.from_utterance_id` | intents made by "type that" / "make that a command" / "scratch that" | Recovery commands (Part 2's Block 6). `recovery` is `type_that`, `make_that_a_command` or `scratch_that`; `from_utterance_id` is the earlier utterance whose words were used. The intent has this utterance's `utterance_id`, `t_start_ms` / `t_end_ms` (where the recovery phrase was said) and its confidence (the user has seen or heard the words back and vouches for them). A dictation intent's `verbatim` and `removed[].word_index` refer to the earlier utterance's words. |
| "type that" -> `mode.decision` (mode `dictation`) + kind `dictation` `type_text` | "type that", "type it" | Types the last words heard (not a recovery phrase, not a setting such as "command mode"), cleaned as Block 7 would for the focused field. `mode.decision.normalized_text` and `checks` are those words'. |
| "make that a command" -> `delete` with `args.scope: "last_dictation"`, `args.intent_id`, then the words' own `mode.decision` + `intent` | "make that a command", "make it a command", "that was a command" | Two pairs, same `utterance_id`. The delete names the last `type_text` Part 2 sent (only while nothing but settings came after it); Block 10 presses Backspace for the length it logged for that intent. Then the same words routed as a command through Blocks 5 and 6 (6b may still pick one for a kind none). v1's `delete` has no args; these are new. |
| "scratch that" -> `delete` with `args.scope: "last_dictation"`, `args.intent_id` | "scratch that" | One pair: the same delete as "make that a command", and nothing after it. "delete that" / "delete it" stay a plain `delete` with no args (`not_supported` in Block 10), since in command mode they can mean the selection. |
| `reason: "nothing_heard"`, `reason: "no_dictation"` | kind none from a recovery command | "type that" with nothing heard yet; "make that a command" or "scratch that" with no dictation since the last command (or that dictation already removed). Silent; never sent to 6b. |

## Proposed for v2 (needs a schema change, so not emitted yet)

| Change | Why |
| --- | --- |
| `intent.kind: "plan"` (with an action such as `run_plan`) and `args.steps` | Multi-step requests ("click send on whatsapp": switch app, then click). The schema's `kind` enum and the contract tests reject it today. Once agreed, `slm_plan_needs_v2` becomes `kind: "plan"`: a one-line change in `SlmEscalation.Map`. |
| `steps[].control_name` | A step after `switch_app` / `open_app` acts on a window that is not in the current snapshot, so it cannot have a `control_id`. Part 4 resolves the name once that window's snapshot arrives. Block 6b no longer produces it: the model picks from the current screen's menu, which has nothing from the next window. Still needed if plans across apps are wanted. |
| Actions `go_forward`, `volume_up`, `volume_down`, `click_pointer`, `click_number` | The partner's short forms (and his full commands "go forward", "volume up", "click 3") need them; today they travel as kind none `needs_v2_action` with `args.v2_action`. Part of C1 (new intent actions) in the v2 proposal. |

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
| `duplicate_intent_id` | dropped | Block 8 (the intent bus): an intent with an `intent_id` it had published already. It never reached Block 9; nothing was done, `method` is `none`, `say` is null. Made by Block 8, so it is not in Block 10's act log. |
| `dialog_waiting` | blocked | `close_window` on the dialog the last `close_window` opened (for example Word's "Save changes?"), while it is still open and within 5 minutes: closing it would press its Cancel and the next close would ask again, so Block 10 leaves it, with no OS call. Block 11 tells the user to answer it. Any other window, other dialogs included, closes as before. |

Say keys (`SayKeys`), with the args each one carries:

| Key | Args | When |
| --- | --- | --- |
| `confirm.ask` | `action`, `name`, `reason` (`confidence` · `slm` · `close_window` · `risky_control`; added for the risk rules) | needs_confirm |
| `confirm.rejected` | `action`, `name` | The user said no |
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
| `heard.type_that` | `heard` (the words) | A dropped command-mode kind none that no SLM pick replaced, for reasons `no_match`, `not_valid_in_state`, `not_said_alone`, `not_confident`, `no_control_match`, `slm_not_a_command`, `slm_unavailable`, `slm_invalid`. Block 11: "Heard '<heard>'. Say 'type that' to type it." Not for `needs_v2_action`, `slm_not_confident` (silent by design), `slm_other_app` or a recovery's own kind none. Dropped results had no `say` before. |

The act log (`demo/output/act-log.jsonl`) leaves the say args that carry words (`text`, `heard`)
out of its lines; Block 11 still gets the whole result.

`CONTRACT.md` has no field reference for `action.result` yet: until the contract partner agrees
the addition, this section is the reference.

## Block 8 (intent bus): no message changes

Block 8 carries `intent` and `action.result` unchanged. What it adds is a rule about
`intent_id`: every source draws ids from Block 8's one counter, so ids are unique across sources
and increase in the order Block 9 sees them. A source with no counter of its own may publish
an intent with `intent_id` 0, which the schema does not allow; Block 8 gives it the next id
before Block 9 or any observer sees it, so no message with id 0 is ever emitted. The one new
error code is `duplicate_intent_id`, in the table above.

## Block 11 (his status bar): intents from its buttons, no field changes

The bar's stop and mode buttons publish ordinary v1 `intent`s on Block 8 with
`source: "pointer"`, `kind: "command"`, `confidence` 1 and no target: `stop`, and `set_mode` with
the spoken phrases' own `args.mode` (`command`, `dictation`, `default`, `listening`). A button
press is not an utterance, but the schema needs `utterance_id` and `snapshot_id` of at least 1,
so they carry the last utterance heard (1 before anything was said) and the latest snapshot;
`source` tells them apart from speech. `t_ms`, `t_start_ms` and `t_end_ms` are the press time.
