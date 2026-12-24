# Requests for the VoicePc code

The vision lane (`--gesture`, 18 Dec 2026) and the engine (`Assistant.Engine`, 23 Dec 2026) do not change the
`src/VoicePc.*` projects. What they would like from them is listed here; until then they work around it as described.

## 1. Listen for one utterance (Step 5, the smile)

**Wanted:** a one-utterance activation on `VoicePc.Activation.ActivationController`, for example
`ListenOnce(TimeSpan wait)`: the gate opens as if hands-free were on, closes when that utterance ends
(or when none starts within `wait`), and the bar shows it as a one-off rather than as hands-free.

**Now:** `Assistant.Voice.ListenOnce` turns hands-free on through the public `SetHandsFree(true)`, and
off again on the next `OnSpeechEnded` or `OnNoSpeech` (or after `gesture.face.listen_wait_ms`, 8 s,
with no speech). It does nothing when hands-free is already on or the talk key is held. While it is
open, the bar shows hands-free.

**Priority:** low. Nothing is `not_supported`; the smile works.

## 2. A talk-key release whose press was never seen (22 Dec 2026)

**Status:** found by reading the code while looking for the 22 Dec bug, where every gesture was held back
because a key read as down. It was not the cause: that key was Next Track (0xB0), not the talk key.

**Wanted:** `PushToTalkKey.OnKey` swallows a talk-key key-up only when it swallowed that press's key-down.
A key-up with no swallowed key-down goes through to Windows.

**Now:** it swallows every event of the talk key (`swallow = options.Suppress`), also a key-up while
`held` is false. If Windows took the key-down without the hook (Right Shift already held when the hook
starts, or a hook call that ran past Windows' time limit), Windows has the key as down and never gets
the key-up. `GetAsyncKeyState` then reads Right Shift as down, and later presses do not clear it while
the app runs, because both their events are swallowed. `CheckStuck` does not help: it only resets the
talk key's own state.

**Priority:** low. Not seen happening, and since 22 Dec gestures leave out a key down for 3 s.

## 3. Regional settings: one text with a number (23 Dec 2026, engine)

**Why now:** the console runs without Windows' regional settings, the new app with them. All tests pass with German and
with Hindi (India) settings, and a test of ours (`CultureTests`) reads the compiled code for places that follow them. In
`VoicePc.*` it finds one.

**Wanted:** `VoicePc.Recognition.VoiceGateDecision.Describe` names the culture for its decibels and its confidence
(`string.Create(CultureInfo.InvariantCulture, $"...")`).

**Now:** on a German PC the app's line about ignored speech says "0,42" instead of "0.42". Nothing reads that text again.

**Priority:** low.

## 4. Regional settings: "™" becomes "tm" in a spoken name (23 Dec 2026, engine)

**Wanted:** `VoicePc.Routing.PhraseNormalizer` drops ™, ® and © before `Normalize(NormalizationForm.FormKC)`.

**Now:** without regional settings (the console) `Normalize` leaves such letters alone. With them, in any language, it turns
"Unison™" into "UnisonTM", so the app "Intel® Unison™" gets a second spoken name, "intel unisontm", next to
"intel unison". Nobody says it, and the right name still works.

**Priority:** low.

## 5. Two programs that start in the same instant (23 Dec 2026, engine)

**Wanted:** `VoicePc.Recognition.Sherpa.SherpaProvider.Cpu` leaves `%TEMP%\voicepc\ort-no-spin.cfg` alone when it is
already there with the right text, or writes it so that two programs can.

**Now:** every program writes that file when it loads the speech model. When several start at once, one of them can end with
"The process cannot access the file". Seen when 4 consoles were started together for a test; `console_check.py` starts them a second apart.

**Priority:** low. The app and the console can't run together, and the app runs once.

## 6. Hide the bar and show it again (23 Dec 2026, the app)

**No longer needed (24 Dec 2026, stage 6):** the app has a status bar of its own (`src/Assistant.Bar`), which is hidden and shown again with its
history and sounds. The console still opens yours, and `BarKeeper` is enough for it.

**Wanted:** `FeedbackBar.Hide()` and `FeedbackBar.Show()`, which keep the bar's state, its history and its sounds.

**Now:** a bar that is closed can't be shown again, so `Assistant.Voice.BarKeeper` opens a new one and tells it the last
events that matter: the microphone, hands-free, the mode, what is being done and the question that waits. Two things are
lost. The list "Recent" starts empty: it could only be filled with the wrong times, because `FeedbackModel` notes when it is
told something, not when it was said. And while the bar is hidden there are no sounds and nothing for a screen reader,
because both come from the bar.

**Priority:** medium, for people who hide the bar and use a screen reader.

## 7. The bar at the bottom of the screen (24 Dec 2026, the app)

**No longer needed (24 Dec 2026, stage 6):** the app's own bar can be at the bottom, and "Bar position" works.

**Wanted:** `FeedbackBarOptions.Position`: top, as now, or bottom, above the taskbar. The history and "What can I say" then
open upwards.

**Now:** the bar is always at the top. The setting "Bar position" in the app says "Coming later".

**Priority:** low, together with the bar's new look.

## 8. Play a sound when asked (24 Dec 2026, the app)

**Wanted:** one public method that plays the sound for "it listens now", such as `Earcons.Play(EarconKind.Listening)`.

**Now:** `VoicePc.Bar.Earcons` is internal. Set-up's page "Test your microphone" has a button "Play a sound" in the design, to hear
whether the speakers work; it is left out.

**Priority:** low.

## 9. The focus in our own window (24 Dec 2026, the app)

**Wanted:** `VoicePc.Platform.Windows.Focus.FocusWatcher` also raises `Changed` for this program's own windows, except the bar and
its panels: for example a constructor option `Func<nint, bool>? watchOwnWindow`, asked with the window in front.

**Now:** `Describe` returns null when the focused element belongs to this process, so going into or out of a text box in the app's
own windows is not noticed. With "Start by itself in a text box" (page Dictation) the words are still typed there, and commands are
still commands, because the engine also reads the screen when somebody begins to speak. Tried on 24 December with recordings and
`--no-act`, in the box "Search settings". What is late is the mode: until about a quarter of a second after the first sound the bar
says "Command mode" in a text box, or "Dictation mode" after leaving one, and "What can I say" lists the commands of that mode.

**Priority:** low.
