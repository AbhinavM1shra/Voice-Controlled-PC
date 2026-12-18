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
