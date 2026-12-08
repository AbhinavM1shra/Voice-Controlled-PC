# Layer 9 (feedback bar) — decisions as built, 7 Dec 2026

What `vpc-bar` does, why each choice was made, and what still waits for other layers. Layers 1–4 are
unchanged apart from two additive events (below); `vpc-listen` keeps working as the console harness.

## What was built

```
RoutingHost.Events (Layers 2–4, unchanged)            PlanRunner (VoicePc.Execution, new)
  captions, finals, routes, modes, levels ──────┬──►  UtteranceRouted → one plan per utterance
  + UtteranceRouted after each final's routes   │     runs steps one at a time, stop at first failure,
                                                │     "stop"/Esc halts; PreviewStepRunner for now
                                                │       │ PlanQueued · StepStarted · StepFinished · PlanFinished
                                                ▼       ▼
                                   FeedbackModel (VoicePc.Feedback, new, portable, tested)
                                   BarState + cues (earcons, screen-reader announcements)
                                                │
                                                ▼
                                   vpc-bar (VoicePc.Bar, new, WPF): BarWindow, PanelWindow
```

| Project | What it holds |
|---|---|
| `VoicePc.Core` | New contracts: `PlanQueued`, `StepStarted`, `StepFinished`, `PlanFinished`, `UserNotice` (Execution/ExecutionEvents.cs) and `UtteranceRouted` (RouteEvents.cs); all traced. |
| `VoicePc.Routing` | `RoutingHost` publishes `UtteranceRouted` after the routes of each final transcript. Nothing else changed. |
| `VoicePc.Execution` | `PlanRunner`, `IStepRunner`, `CommandStep`, `StepResult`, `PreviewStepRunner`. Portable. |
| `VoicePc.Feedback` | `FeedbackModel` (everything the bar decides), `BarState`, `CommandText` (titles), `PhraseDisplay` (help wording). Portable, no UI framework. |
| `VoicePc.Bar` | Since 8 Dec a WPF library: `FeedbackBar` (public) opens the bar and drop-down panel on their own UI thread in any .NET process; app-bar docking and no-activate interop, earcons, theme. |
| `VoicePc.Bar.App` | `vpc-bar`: pipeline wiring (`VoiceSession`), help built from the grammar, the plan runner with the preview runner; opens the bar through `FeedbackBar`. |
| `VoicePc.Platform.Windows` | `FocusWatcher` now ignores focus inside our own process, so the bar can never flip the mode. |

## Decisions

1. **WPF, not WinUI 3, for the bar.** Decision 1 names WinUI 3 for the host. The bar needs a
   top-docked, always-on-top window that never takes focus, and the overlays coming in Layer 6/7
   (numbers, grid) need click-through transparency; the architecture doc already says WinUI 3 is
   awkward there and points to Win32/WPF. WPF also runs unpackaged with no Windows App Runtime, and
   gives UI Automation peers and notification events for free. All decisions about *what* to show live
   in the portable `VoicePc.Feedback`, so a later WinUI 3 host only redraws `BarState`. The UI is built
   in C# rather than XAML so it could be type-checked in the cloud sandbox (see Verification).

2. **Docked like Voice Access, with a float option.** Microsoft describes Voice Access's UI as a
   horizontal bar docked at the top of the screen holding a microphone button, a real-time
   transcription area, a command status area, and Settings and Help buttons; it cannot be moved and is
   "fixed at the top of your main screen, so it won't hide anything else". We dock the same way, as a
   real app bar (`SHAppBarMessage`: `ABM_NEW` → `ABM_QUERYPOS` → `ABM_SETPOS`, re-positioned on
   `ABN_POSCHANGED`, `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, re-registered when Explorer restarts,
   `ABM_REMOVE` on every exit path), so maximised windows move down instead of hiding under it. On
   `ABN_FULLSCREENAPP` the bar drops out of topmost so videos and slide shows are not covered. Users
   of Voice Access ask for a way to minimise or move its bar, so ours can also float (pin button or
   `--float`): a rounded 1040-DIP strip at the top centre, draggable, reserving no space. Docking is
   applied after `Show()` returns, because WPF applies its own placement after `SourceInitialized`.

3. **Never takes focus.** `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` (no Alt+Tab, no taskbar button),
   `WM_MOUSEACTIVATE → MA_NOACTIVATE`, `ShowActivated = false`, every control `Focusable = false`.
   Clicking the bar leaves keyboard focus in the app being dictated into. Belt and braces:
   `FocusWatcher` drops focus reports from our own process, so even an accidental activation (a
   drag, a panel) cannot switch Dictation to Command.

4. **What the bar shows, left to right.**
   - **Microphone**: Ready (push-to-talk idle), Listening, Hearing (an utterance is open), Sleeping,
     Paused (half-duplex), Problem; a ring scales with the input level while listening. Click = hands-
     free on/off (wake up while asleep), as Voice Access's microphone button toggles listening.
   - **Mode chip**: Command / Dictation / Sleeping (Spelling is shelved), tinted per mode, with "follows focus" or
     "fixed". Click cycles default → command → dictation → default.
   - **Caption**: live partial text (lighter, may change) while speaking; "recognising" once speech
     ends; then the committed transcript with every part that was routed as a command shown as a chip
     ("[Open Chrome] [Close edge]", "review the budget [next item] book the venue"), ignored words
     struck through, and the router's decision beside it ("2 commands", "Text + 1 command", "Not a
     known command", "Ignored: only filler words"). The newest words stay in view. Partial text never
     reaches the target app (architecture doc, "commit on endpoint"); only the bar shows it.
   - **Hint line**: explains routing in plain words — "Typed as text. To run a command while
     dictating, pause before and after it." (`NotIsolated`), the low-confidence variant, "Didn't catch
     that" (empty, or an unknown phrase below 0.5 confidence), spelling errors, sleeping — plus notices
     from any layer (`UserNotice`: errors, warnings, questions such as "Say “confirm” to …", and Layer
     5's future "Did you mean…?"). In Spelling mode it would show the letters spelled so far (shelved:
     the mode cannot be entered for now, but the display code stays).
   - **Now / Next**: the step running now (spinner) and the next one, across plans, with "+N more";
     "NOW 1/2" for multi-step plans. Plain dictation has no queue (the caption already says it). When a
     plan ends, the line shows its result for 6 s: "Done: 2 steps", the step's own message, the failure
     reason, "Stopped", or, in preview, the titles ("Open Notepad → Close Notepad", "shown, not carried
     out").
   - **PREVIEW badge** while Layers 5, 7 and 8 do not exist, **Stop** (only while something can be
     stopped), **Help**, **History**, **Dock/Float**, **Close**.

5. **Titles come from the command, not the recogniser's casing.** `CommandText` fills a title per id
   ("Open {app}", "Scroll {direction}[ × {count}]", "Minimise {app|the window}") with Start-menu display
   names ("chrome" → "Google Chrome"); ids without one fall back to the words as spoken. Layer 5a's YAML
   `description` field should replace this table.

6. **Execution contract.** One plan per utterance; steps in spoken order; one step at a time (Layer 7
   "one action at a time"); stop at the first failure and skip the rest; "stop"/"cancel"/Esc or the
   Stop button cancels the running step and drops queued plans; more than 6 waiting plans drops the
   oldest ("Dropped: too many commands waiting") so a burst of speech cannot leave stale actions. A
   "stop" said in the same breath as commands cancels them. `UtteranceRouted` closes each final's batch
   of routes, so the runner never has to guess whether a chain is complete. Layer 5's LLM plans can be
   queued with `PlanRunner.Enqueue`.

7. **Preview until Layers 5, 7 and 8 exist.** `PreviewStepRunner` shows each command as running for
   700 ms (`--preview-step`), dictation for 150 ms, and reports `Previewed`; nothing happens on the PC.
   It fails exactly where the real engines would, with their wording: "Not a command I know: “…”" (with
   the hint to say "what can I say") and "No app called “…” found". "What can I say" is real: it opens
   the help panel.

8. **Earcons, sparingly.** Synthesised at start-up (no files): rising two-tone for listening on / awake,
   falling for off / asleep, low two-tone for errors, double beep for questions; peak ≈ −16 dBFS. No
   sound per command or per utterance (Voice Access does not beep per command). A phrase that is no
   command at all — common in Command mode, as the 6 Dec trace shows ("Okay.", "Mm-hmm. Used it.") —
   gets a neutral result and no error sound; recognised commands that fail get the error sound. The same
   earcon is not repeated within 1.5 s ("start listening" while asleep both wakes and turns hands-free
   on). Half-duplex: the chime mutes listening for its length + 120 ms through
   `ActivationController.BeginPlayback`, only when no utterance is open and the talk key is up; the bar
   shows "Paused" only if a mute lasts longer than 600 ms, so chimes do not flicker the microphone.
   `--no-earcons` turns them off.

9. **Screen readers.** Results, errors, questions, mode changes the user asked for (not the ones that
   follow focus, which happen on every click), hands-free and sleep changes are raised as UI Automation
   notification events (`AutomationPeer.RaiseNotificationEvent`, WPF on .NET 6–10) from the window's own
   peer; errors and questions use `ImportantMostRecent`. Every control has an automation name. Captions
   are not announced as they change (they would talk over the user). `--no-announce` turns this off.
   To confirm on the laptop: that Narrator speaks notifications from a window that is not in the
   foreground.

10. **"What can I say".** Built from the live grammar for the current mode, so it never drifts from
    what is recognised: commands grouped (apps and windows; click, scroll and move; edit and search;
    system), dictation commands while dictating, the spelling alphabet while spelling, the control
    phrases, and tips (talk key, double tap, "type …", "command …", chains, "stop"). Opens by voice or
    the ? button; "stop" closes it.

11. **History.** The last 30 utterances: time, what was heard, what happened (updated when its plan
    ends). Useful for spotting misrecognitions during the week-1 recordings.

12. **Theme and DPI.** Follows the Windows app theme (light/dark) and high contrast, and rebuilds when
    either changes; per-monitor DPI v2 manifest, the app bar sized in physical pixels for its monitor.

13. **Hostable in another process's own UI thread (8 Dec).** Assistant.Voice, a plain .NET 10
    console app whose steps really run, hosts the bar in-process rather than over a pipe, so the
    words shown never leave the process. `FeedbackBar.StartAsync` starts an STA thread with its own
    WPF dispatcher (no `Application` object), shows the bar and returns; `Post`/`PumpAsync` take
    events from any thread; `Closed` completes when the user closes it. The host's buttons are
    callbacks — `OnStop`, `OnModeRequested(ControlAction)` (they become its `stop` / `set_mode`
    intents), called on a thread-pool thread so a slow handler cannot freeze the bar — and the
    microphone goes to the `ActivationController` the host passes, as in vpc-bar. A null callback
    hides its control; `Help` is supplied by the host (`HelpSection`/`HelpItem` in VoicePc.Feedback),
    because the host's commands are its own. The process is made per-monitor DPI aware before the
    first window unless it already chose. vpc-bar now uses the same entry point, so the hosted path is
    the one exercised every day.
14. **Say when the microphone is muted (8 Dec).** On the first run after the split, the bar heard
    nothing because the microphone was muted, and nothing on screen said so; the trace only showed
    the gate opening with no utterance. Three changes:
    - **Windows' mute** is followed by the capture (`IAudioEndpointVolume` through NAudio's
      `MMDevice.AudioEndpointVolume`: read on open, change notifications after; for a routed stream,
      the current default microphone) and carried as `CaptureStatus.DeviceMuted`. The bar shows a
      crossed-out microphone, "Microphone muted · unmute it with the mic-mute key or in Quick
      Settings", announces "Microphone muted" / "Microphone on" without a sound (the user did it,
      and the laptop shows its own sign), and answers a talk-key press or hands-free while muted
      with an amber warning and the error sound instead of "Listening".
    - **Silence Windows does not report** (a mute inside the driver, say) is caught from the levels:
      while listening, one second of nothing but digital silence (below −90 dBFS; a quiet room on
      the laptop measured about −50) gives "No sound from the microphone. Is it muted?", once, and
      it goes as soon as any sound arrives. A hold that ends sooner is judged from its summary
      (below).
    - **Every listening session is summarised** by Layer 2 (`ListeningEnded`: frames, speech frames,
      silent frames, peak and average level, utterances) and traced as a `listening` record, so a
      hold that produced nothing explains itself in `run.jsonl`.

## Verification

The cloud sandbox cannot reach NuGet, so NAudio, sherpa-onnx, NUnit and the WPF targeting pack were
unavailable there.

- **Portable code**: `VoicePc.Core`, `VoicePc.Execution` and `VoicePc.Feedback` built with the real
  SDK. 38 new tests (feedback model 19, plan runner 8, titles and help wording 11) plus the existing
  router and grammar suites (64) ran against a strict stand-in for NUnit's API: 102 of 102 pass,
  including an end-to-end test from `RoutingHost` through `PlanRunner` to `FeedbackModel`. A deliberate
  break in a title was caught by two tests.
- **The bar**: type-checked with the real sources of every project against a stand-in of the WPF API
  it uses (the real signatures) and of the NuGet-backed classes; no errors or nullability warnings.
  It has **not** been compiled against real WPF or run. First real build and run: the laptop.
- **8 Dec (mute and silence)**: NAudio 3.3.0 is now built from its tagged source in the sandbox, so
  VoicePc.Audio and VoicePc.Platform.Windows (WASAPI capture included) are type-checked against the
  real library, not a stand-in. The Layer 2 pipeline and endpointer tests now run there too (30 of
  30, 4 new for `ListeningEnded`), and the feedback model's suite is 108 of 108 (5 new: muted
  state, talking while muted, silence warning and its clearing, quiet room, short silent hold).

## Open, and next

- On the laptop: build, run the first-check list in the README, and note anything that misbehaves
  (docking on the laptop's DPI, no-activate while dictating into Word and Notepad, Narrator).
- Esc as a global "stop" (the console had it): the low-level hook could watch Esc while something is
  running. Voice "stop" and the Stop button work now.
- Layer 5/7/8 step runners replace `PreviewStepRunner`; Layer 6/7 overlays (numbers, grid, target
  highlight) go into `VoicePc.Bar` as click-through WPF windows.
- `uiAccess="true"` (to stay above elevated windows, as Voice Access does) needs a signed build in
  Program Files: with MSIX packaging.
- A settings panel (talk key, pauses, earcons, docking) — Layer 9 "Settings" — after the V1 showcase.

Sources: Microsoft Support, [Get started with voice access](https://support.microsoft.com/en-us/topic/get-started-with-voice-access-bd2aa2dc-46c2-486c-93ae-3d75f7d053a4)
and [Voice access FAQ](https://support.microsoft.com/en-us/accessibility/windows/voice-access/voice-access-frequently-asked-questions-faqs);
Microsoft Q&A threads asking to minimise or move the bar ([1](https://learn.microsoft.com/en-us/answers/a/8072404), [2](https://learn.microsoft.com/en-us/answers/a/7568166));
Win32 docs, [SHAppBarMessage](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shappbarmessage)
and [Application desktop toolbars](https://learn.microsoft.com/en-us/windows/win32/shell/application-desktop-toolbars);
.NET API docs, [AutomationPeer.RaiseNotificationEvent](https://learn.microsoft.com/en-us/dotnet/api/system.windows.automation.peers.automationpeer.raisenotificationevent).
