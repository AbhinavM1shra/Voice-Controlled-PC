# Requests for the VoicePc code (vision lane)

The vision lane (`--gesture`, 18 Dec 2026) does not change the `src/VoicePc.*` projects. What it would
like from them is listed here; until then it works around it as described.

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
