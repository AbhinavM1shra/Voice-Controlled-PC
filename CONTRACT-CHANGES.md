# Contract changes pending agreement

Additions Part 2 makes or proposes on top of contract v1. **The version stays 1**: nothing here
renames or removes a field, and every message still validates against `contract/contract.schema.json`.
The contract files themselves are unchanged. Agree these with the contract partner before v2;
see also the v2 proposal doc (changes C1-C10, decisions D1-D6).

## In use now (inside v1's open `intent.args`)

| Addition | Where | Why |
| --- | --- | --- |
| `reason: "no_control_match"` | kind none from a `<control>` phrase | Every command kind none now says why; block 6b branches on it. |
| `reason: "slm_invalid"` | kind none after block 6b | The SLM answered, but validation rejected it (not a number, a number not on the menu, no app name for an app item). `args.slm_rejected` says what. |
| `reason: "slm_unavailable"` | kind none after block 6b | The SLM timed out (slm.timeout_ms) or the service died mid-call. |
| `reason: "slm_not_a_command"` | kind none after block 6b | The SLM answered 0: the words are not a request to the computer. Silent: nothing for the user. |
| `reason: "slm_not_confident"` | kind none after block 6b | The SLM picked a menu item, but the server's probability for it is below `slm.min_answer_confidence`. Silent. |
| `reason: "slm_plan_needs_v2"` + `args.steps` | kind none after block 6b | A valid 2-3 step plan. v1 has no `kind: "plan"`, so it travels as kind none with the validated steps; Part 4 can ignore it until v2. Not emitted now: the model answers with one menu number, which cannot express a plan. |
| `args.grammar_reason` | kind none after block 6b | The grammar's own reason, kept when 6b replaces `reason`. |
| `args.source: "slm"`, `args.slm_latency_ms`, `args.model` | every intent block 6b touched | Shows which intents came from the model, how long it took, and which model. |
| `args.heard`, `args.matched_phrase`, `args.reason` | every command kind none | Already in use since the command-mode work; listed here for completeness. |

## Proposed for v2 (needs a schema change, so not emitted yet)

| Change | Why |
| --- | --- |
| `intent.kind: "plan"` (with an action such as `run_plan`) and `args.steps` | Multi-step requests ("click send on whatsapp": switch app, then click). The schema's `kind` enum and the contract tests reject it today. Once agreed, `slm_plan_needs_v2` becomes `kind: "plan"`: a one-line change in `SlmEscalation.Map`. |
| `steps[].control_name` | A step after `switch_app` / `open_app` acts on a window that is not in the current snapshot, so it cannot have a `control_id`. Part 4 resolves the name once that window's snapshot arrives. Block 6b no longer produces it: the model picks from the current screen's menu, which has nothing from the next window. Still needed if plans across apps are wanted. |
