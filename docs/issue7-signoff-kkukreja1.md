# Issue 7 (decision 5): what kkukreja1 needs to agree to

Block 6b now uses Qwen3-4B tool calls by default (`slm.mode: tool_calls` in
`data/understand.yaml`). With no Qwen3 server, it falls back to the Phi-4-mini menu, so nothing
breaks until the model is served. It has been tested with fakes only. README, "Block 6b with
tool calls", has the details.

Please confirm or change each of these:

1. **The model.** `OpenVINO/Qwen3-4B-int4-ov`, about 2.3 GB, Apache-2.0. It needs OVMS / OpenVINO
   2026.0 or newer; the laptop runs OVMS 2026.5.0. Download it once with the `--pull` command in
   the README. The model replaces Phi-4-mini on port 8000. Only one model is served, and with
   only Qwen3 served the menu fallback asks Qwen3 too.
2. **The OVMS flags.** `--tool_parser hermes3` (OVMS has no `qwen3` tool parser; its docs say
   hermes3 works for Qwen3), `--reasoning_parser qwen3`, `--task text_generation`,
   `--target_device GPU` and `--enable_prefix_caching true`. Part 2 also turns thinking off on
   each request (`chat_template_kwargs.enable_thinking: false`). `scripts/ovms-gpu.ps1` serves
   it; `-Model Phi4` serves the old model.
3. **The GPU, not the NPU.** For now Block 6b stays on the GPU, as in the 8 Dec NPU experiment.
   On the NPU, Qwen3-4B needs its own channel-wise export, about 8 GB of downloads. That would
   mean measuring `--max_prompt_len` with `Assistant.SlmProbe --mode tool_calls`, and OVMS gives
   no logprobs there. `scripts/ovms-npu.ps1` is ready for it.
4. **The contract additions.** These need no schema change; they are listed in
   CONTRACT-CHANGES.md.
   - Intent args `slm_mode`, `plan_id`, `plan_step` and `plan_steps`.
   - Say keys `confirm.plan_step` and `plan.step_skipped`.
   - `plan_steps` on `confirm.ask`.

   A plan becomes several ordinary v1 commands that share one `utterance_id`, so the v2
   `kind: "plan"` is no longer needed for 6b.
5. **Block 9 on plans.** A plan asks once, on step 1, and its later steps wait for that answer.
   After a yes, every later step still goes through the risk rules: close_window, a risky
   control, risky keys and low confidence. Any step that hits one asks again. A no, no answer, a
   newer question or stop drops every waiting step. Tool calls have no logprobs, so a step's
   confidence is speech × 0.75.
6. **The limits.** These values are guesses until the first real run:
   - At most 5 steps per plan (`slm.max_plan_steps`).
   - A 4 s budget for a tool-call answer (`slm.tool_timeout_ms`), against 1.5 s for the menu.
   - 320 answer tokens.
7. **His bar.** For a plan, the question reads "Scroll, then 1 more step? Say yes or no." Later
   steps show no question of their own (`BarFeed`).
8. **Memory (corrected 10 Dec).** The target laptop is this one: Core Ultra 7 258V, Arc 140V,
   32 GB (24 GB was a wrong number), so the 258V results are from the target. Its Arc GPU shares
   system memory, so a sanity check of Qwen3-4B INT4 (about 2.3 GB) plus Parakeet and Silero is
   still worth running. The exact PowerShell command, to run while OVMS and `Assistant.Voice` are
   up, is in README.md under "Memory on the target laptop".

Still to do once the model is served (not done here): `:slm status`; then
`Assistant.SlmProbe --mode tool_calls --say "..."` for prompt length and speed; then `:bench`
against the suite, to compare with Phi-4-mini's 115 of 128.
