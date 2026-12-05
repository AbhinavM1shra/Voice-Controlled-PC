# Message contract: Part 1 → Part 2 → Part 4

Contract version 1. Machine-checkable schema: `contract.schema.json`. All examples: `examples.json`.

## Which formats must match exactly

| Message | From → To | Who owns it | Must match? |
| --- | --- | --- | --- |
| `speech.partial`, `speech.final`, `speech.no_speech` | Part 1 (block 4) → Part 2 | Part 1 builder | **Yes: the handover contract** |
| `screen.snapshot` | Part 3 → Part 2 | Part 3 builder (faked until ready) | **Yes** |
| `intent` | Part 2 (blocks 6, 7) → Part 4 | Part 2 builder | **Yes** |
| `audio.chunk`, `activation.start`, `vad.score`, `utterance.end` | Inside Part 1 (blocks 1–3) | Part 1 builder | Logs only; may change |
| `mode.decision` | Inside Part 2 (block 5) | Part 2 builder | Logs only; may change |

## Rules for every message

- Every message has `type` (which message), `v` (contract version, now 1) and `t_ms` (shared app clock in milliseconds since start).
- Keys are `snake_case`. Times end in `_ms`. Confidences are numbers from 0 to 1.
- Fixed choices are lowercase strings from the lists in the schema (for example `push_to_talk`).
- `utterance_id` links every message from one stretch of speech; `snapshot_id` links decisions to the screen they used.
- Unknown values are `null`, never left out (for example word times before alignment exists).
- In C# these are records; JSON is used for logs, test files and this document.
- Breaking change (rename, remove, change meaning) = bump `v` and tell the other person. Adding an optional field needs no bump.

## Field reference

### `audio.chunk`

Block 1 -> 2. Metadata only; the audio samples travel in memory, never as JSON.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `chunk` | integer | Running chunk number. |
| `sample_rate` | always `16000` |  |
| `channels` | always `1` |  |
| `samples` | integer | 1536 samples = 96 ms. |
| `format` | always `float32` |  |

### `activation.start`

Block 2: listening has started.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `source` | `push_to_talk` · `hands_free` · `wake_word` · `switch` |  |
| `preroll_ms` | integer |  |
| `profile` | `default` · `stammer` |  |

### `vad.score`

Block 2: speech probability for one 32 ms window. For logs and tuning.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `prob` | number |  |

### `utterance.end`

Block 3: the user has finished.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `reason` | `key_released` · `silence` · `cancelled` · `max_length` |  |
| `silence_ms` | integer or null | Silence that ended it; null unless reason is 'silence'. |
| `audio_ms` | integer |  |

### `speech.partial`

Block 4 -> Part 2: words so far. May change; never act on it.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `text` | string |  |

### `speech.final`

Block 4 -> Part 2: the finished result. THE Part 1 output.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `text` | string | Verbatim: fillers and repeats kept. |
| `confidence` | number |  |
| `words` | array |  |
| `activation` | `push_to_talk` · `hands_free` · `wake_word` · `switch` |  |
| `end_reason` | `key_released` · `silence` · `cancelled` · `max_length` |  |
| `profile` | `default` · `stammer` |  |
| `audio_ms` | integer |  |
| `latency_ms` | integer | End of speech to text ready. |
| `model` | string |  |

### `speech.no_speech`

Block 4 -> Part 2: sound but no words (cough, noise). Part 2 ignores it.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `audio_ms` | integer |  |
| `activation` | `push_to_talk` · `hands_free` · `wake_word` · `switch` |  |
| `end_reason` | `key_released` · `silence` · `cancelled` · `max_length` |  |

### `screen.snapshot`

Part 3 -> Part 2: what is on screen right now.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `snapshot_id` | integer |  |
| `focused_app` | object |  |
| `focused_field` | object or null |  |
| `list_state` | `none` · `bullet` · `numbered` | Whether the cursor is inside a list the assistant started. |
| `controls` | array |  |

### `mode.decision`

Block 5: command or dictation, and why. Internal to Part 2; useful in logs.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `snapshot_id` | integer |  |
| `mode` | `command` · `dictation` · `spelling` · `sleep` · `ignore` |  |
| `normalized_text` | string | Lowercased, stammered repeats merged. |
| `checks` | object |  |
| `dictation_style` | `clean` · `verbatim` |  |

### `intent`

Blocks 6 and 7 -> Part 4: THE Part 2 output. What should happen, to what, and how sure.

| Field | Type / allowed values | Meaning |
| --- | --- | --- |
| `v` | always `1` | Contract version. Bump on any breaking change. |
| `t_ms` | integer | Shared app clock: milliseconds since the app started (monotonic). |
| `intent_id` | integer |  |
| `utterance_id` | integer | Ties together every message of one utterance. |
| `snapshot_id` | integer |  |
| `source` | `speech` · `key` · `switch` · `gesture` · `pointer` |  |
| `kind` | `command` · `dictation` · `clarify` · `none` |  |
| `action` | see schema (list of actions) |  |
| `target` | object or null |  |
| `args` | object |  |
| `confidence` | number |  |
| `t_start_ms` | integer |  |
| `t_end_ms` | integer |  |

## Worked examples

### Example A: Command: "click send" in an Outlook email

Screen snapshot Part 2 uses (from Part 3, or the fake):

```json
{
  "type": "screen.snapshot",
  "v": 1,
  "t_ms": 147050,
  "snapshot_id": 900,
  "focused_app": {
    "process": "OUTLOOK.EXE",
    "name": "Outlook",
    "window_title": "Re: Quarterly review - Message"
  },
  "focused_field": {
    "name": "Message body",
    "control_type": "Document",
    "kind": "rich_text",
    "is_password": false
  },
  "list_state": "none",
  "controls": [
    {
      "id": "c1",
      "name": "Send",
      "control_type": "Button",
      "automation_id": "SendButton",
      "rect": [
        12,
        140,
        64,
        56
      ],
      "patterns": [
        "invoke"
      ],
      "enabled": true
    },
    {
      "id": "c2",
      "name": "Attach File",
      "control_type": "Button",
      "automation_id": "AttachFile",
      "rect": [
        90,
        140,
        72,
        56
      ],
      "patterns": [
        "invoke",
        "expand_collapse"
      ],
      "enabled": true
    },
    {
      "id": "c3",
      "name": "Sent Items",
      "control_type": "TreeItem",
      "automation_id": "Folder_SentItems",
      "rect": [
        8,
        420,
        180,
        28
      ],
      "patterns": [
        "selection_item"
      ],
      "enabled": true
    },
    {
      "id": "c4",
      "name": "Message body",
      "control_type": "Document",
      "automation_id": "Body",
      "rect": [
        200,
        300,
        900,
        500
      ],
      "patterns": [
        "value"
      ],
      "enabled": true
    }
  ]
}
```

**1 Audio capture**

```json
{"type": "audio.chunk", "v": 1, "t_ms": 147004, "chunk": 1532, "sample_rate": 16000, "channels": 1, "samples": 1536, "format": "float32"}
```

**2 Activation**

```json
{"type": "activation.start", "v": 1, "t_ms": 147100, "utterance_id": 41, "source": "push_to_talk", "preroll_ms": 2000, "profile": "default"}
```

**2 Activation (VAD)**

```json
{"type": "vad.score", "v": 1, "t_ms": 147260, "utterance_id": 41, "prob": 0.96}
```

**4 Recognition (partial)**

```json
{"type": "speech.partial", "v": 1, "t_ms": 147600, "utterance_id": 41, "text": "click"}
```

**3 End-of-speech**

```json
{"type": "utterance.end", "v": 1, "t_ms": 148340, "utterance_id": 41, "reason": "key_released", "silence_ms": null, "audio_ms": 1240}
```

**4 Recognition (final) = Part 1 output**

```json
{
  "type": "speech.final",
  "v": 1,
  "t_ms": 148488,
  "utterance_id": 41,
  "activation": "push_to_talk",
  "end_reason": "key_released",
  "profile": "default",
  "audio_ms": 1240,
  "model": "moonshine-v2-small-int8",
  "text": "click send",
  "confidence": 0.93,
  "latency_ms": 148,
  "words": [
    {
      "w": "click",
      "start_ms": 120,
      "end_ms": 410,
      "conf": 0.95
    },
    {
      "w": "send",
      "start_ms": 470,
      "end_ms": 820,
      "conf": 0.91
    }
  ]
}
```

**5 Mode router**

```json
{
  "type": "mode.decision",
  "v": 1,
  "t_ms": 148490,
  "utterance_id": 41,
  "snapshot_id": 900,
  "mode": "command",
  "normalized_text": "click send",
  "checks": {
    "known_phrase": true,
    "valid_in_state": true,
    "said_alone": true,
    "confident": true
  },
  "dictation_style": "clean"
}
```

**6 Command engine = Part 2 output**

```json
{
  "type": "intent",
  "v": 1,
  "t_ms": 148491,
  "intent_id": 301,
  "utterance_id": 41,
  "snapshot_id": 900,
  "source": "speech",
  "kind": "command",
  "action": "invoke",
  "target": {
    "control_id": "c1",
    "name": "Send",
    "control_type": "Button",
    "app": "Outlook"
  },
  "args": {
    "matched_phrase": "click <control>",
    "match_score": 1.0
  },
  "confidence": 0.93,
  "t_start_ms": 147220,
  "t_end_ms": 147920
}
```

*Next:* Part 4: sending always needs confirmation, so it asks "Send email?" before pressing.

### Example B: Dictation with fillers and a self-correction, in the Outlook message body

Screen snapshot Part 2 uses (from Part 3, or the fake):

```json
{
  "type": "screen.snapshot",
  "v": 1,
  "t_ms": 147050,
  "snapshot_id": 900,
  "focused_app": {
    "process": "OUTLOOK.EXE",
    "name": "Outlook",
    "window_title": "Re: Quarterly review - Message"
  },
  "focused_field": {
    "name": "Message body",
    "control_type": "Document",
    "kind": "rich_text",
    "is_password": false
  },
  "list_state": "none",
  "controls": [
    {
      "id": "c1",
      "name": "Send",
      "control_type": "Button",
      "automation_id": "SendButton",
      "rect": [
        12,
        140,
        64,
        56
      ],
      "patterns": [
        "invoke"
      ],
      "enabled": true
    },
    {
      "id": "c2",
      "name": "Attach File",
      "control_type": "Button",
      "automation_id": "AttachFile",
      "rect": [
        90,
        140,
        72,
        56
      ],
      "patterns": [
        "invoke",
        "expand_collapse"
      ],
      "enabled": true
    },
    {
      "id": "c3",
      "name": "Sent Items",
      "control_type": "TreeItem",
      "automation_id": "Folder_SentItems",
      "rect": [
        8,
        420,
        180,
        28
      ],
      "patterns": [
        "selection_item"
      ],
      "enabled": true
    },
    {
      "id": "c4",
      "name": "Message body",
      "control_type": "Document",
      "automation_id": "Body",
      "rect": [
        200,
        300,
        900,
        500
      ],
      "patterns": [
        "value"
      ],
      "enabled": true
    }
  ]
}
```

**1 Audio capture**

```json
{"type": "audio.chunk", "v": 1, "t_ms": 151904, "chunk": 1583, "sample_rate": 16000, "channels": 1, "samples": 1536, "format": "float32"}
```

**2 Activation**

```json
{"type": "activation.start", "v": 1, "t_ms": 152000, "utterance_id": 42, "source": "push_to_talk", "preroll_ms": 2000, "profile": "default"}
```

**2 Activation (VAD)**

```json
{"type": "vad.score", "v": 1, "t_ms": 152160, "utterance_id": 42, "prob": 0.96}
```

**4 Recognition (partial)**

```json
{"type": "speech.partial", "v": 1, "t_ms": 152500, "utterance_id": 42, "text": "um I think we should"}
```

**4 Recognition (partial)**

```json
{"type": "speech.partial", "v": 1, "t_ms": 153000, "utterance_id": 42, "text": "um I think we should uh we should move the review"}
```

**3 End-of-speech**

```json
{"type": "utterance.end", "v": 1, "t_ms": 157800, "utterance_id": 42, "reason": "key_released", "silence_ms": null, "audio_ms": 5800}
```

**4 Recognition (final) = Part 1 output**

```json
{
  "type": "speech.final",
  "v": 1,
  "t_ms": 157960,
  "utterance_id": 42,
  "activation": "push_to_talk",
  "end_reason": "key_released",
  "profile": "default",
  "audio_ms": 5800,
  "model": "moonshine-v2-small-int8",
  "text": "um I think we should uh we should move the review to Tuesday no Wednesday",
  "confidence": 0.88,
  "latency_ms": 160,
  "words": [
    {
      "w": "um",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "I",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "think",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "we",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "should",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "uh",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "we",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "should",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "move",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "the",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "review",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "to",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "Tuesday",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "no",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    },
    {
      "w": "Wednesday",
      "start_ms": null,
      "end_ms": null,
      "conf": null
    }
  ]
}
```

**5 Mode router**

```json
{
  "type": "mode.decision",
  "v": 1,
  "t_ms": 157965,
  "utterance_id": 42,
  "snapshot_id": 900,
  "mode": "dictation",
  "normalized_text": "um i think we should uh we should move the review to tuesday no wednesday",
  "checks": {
    "known_phrase": false,
    "valid_in_state": true,
    "said_alone": false,
    "confident": true
  },
  "dictation_style": "clean"
}
```

**7 Dictation engine = Part 2 output**

```json
{
  "type": "intent",
  "v": 1,
  "t_ms": 157975,
  "intent_id": 302,
  "utterance_id": 42,
  "snapshot_id": 900,
  "source": "speech",
  "kind": "dictation",
  "action": "type_text",
  "target": {
    "control_id": "c4",
    "name": "Message body",
    "control_type": "Document",
    "app": "Outlook"
  },
  "args": {
    "text": "I think we should move the review to Wednesday.",
    "verbatim": "um I think we should uh we should move the review to Tuesday no Wednesday",
    "removed": [
      {
        "text": "um",
        "kind": "filler",
        "word_index": [
          0,
          0
        ]
      },
      {
        "text": "uh",
        "kind": "filler",
        "word_index": [
          5,
          5
        ]
      },
      {
        "text": "we should",
        "kind": "repeat",
        "word_index": [
          6,
          7
        ]
      },
      {
        "text": "Tuesday no",
        "kind": "self_correction",
        "word_index": [
          12,
          13
        ],
        "conf": 0.93
      }
    ],
    "highlight": [
      "Tuesday no"
    ],
    "format": "rich_text"
  },
  "confidence": 0.88,
  "t_start_ms": 152000,
  "t_end_ms": 157800
}
```

*Next:* Part 4: typing is safe, so it types the clean sentence; "show changes" can show what was removed.

### Example C: Stammered command: "c-c-close this" with Word open (hands-free, stammer profile)

Screen snapshot Part 2 uses (from Part 3, or the fake):

```json
{
  "type": "screen.snapshot",
  "v": 1,
  "t_ms": 310020,
  "snapshot_id": 905,
  "focused_app": {
    "process": "WINWORD.EXE",
    "name": "Word",
    "window_title": "Report.docx - Word"
  },
  "focused_field": {
    "name": "Page 1 content",
    "control_type": "Document",
    "kind": "rich_text",
    "is_password": false
  },
  "list_state": "none",
  "controls": [
    {
      "id": "c1",
      "name": "Report.docx - Word",
      "control_type": "Window",
      "automation_id": "WordMainWindow",
      "rect": [
        0,
        0,
        1920,
        1080
      ],
      "patterns": [
        "window"
      ],
      "enabled": true
    },
    {
      "id": "c2",
      "name": "Bold",
      "control_type": "Button",
      "automation_id": "Bold",
      "rect": [
        300,
        90,
        28,
        28
      ],
      "patterns": [
        "toggle"
      ],
      "enabled": true
    },
    {
      "id": "c3",
      "name": "Page 1 content",
      "control_type": "Document",
      "automation_id": "Body",
      "rect": [
        400,
        200,
        1100,
        800
      ],
      "patterns": [
        "value",
        "scroll"
      ],
      "enabled": true
    }
  ]
}
```

**1 Audio capture**

```json
{"type": "audio.chunk", "v": 1, "t_ms": 310004, "chunk": 3230, "sample_rate": 16000, "channels": 1, "samples": 1536, "format": "float32"}
```

**2 Activation**

```json
{"type": "activation.start", "v": 1, "t_ms": 310100, "utterance_id": 43, "source": "hands_free", "preroll_ms": 2000, "profile": "stammer"}
```

**2 Activation (VAD)**

```json
{"type": "vad.score", "v": 1, "t_ms": 310260, "utterance_id": 43, "prob": 0.96}
```

**4 Recognition (partial)**

```json
{"type": "speech.partial", "v": 1, "t_ms": 310600, "utterance_id": 43, "text": "c c close"}
```

**3 End-of-speech**

```json
{"type": "utterance.end", "v": 1, "t_ms": 313200, "utterance_id": 43, "reason": "silence", "silence_ms": 1500, "audio_ms": 3100}
```

**4 Recognition (final) = Part 1 output**

```json
{
  "type": "speech.final",
  "v": 1,
  "t_ms": 313350,
  "utterance_id": 43,
  "activation": "hands_free",
  "end_reason": "silence",
  "profile": "stammer",
  "audio_ms": 3100,
  "model": "moonshine-v2-small-int8",
  "text": "c c close this",
  "confidence": 0.81,
  "latency_ms": 150,
  "words": [
    {
      "w": "c",
      "start_ms": 200,
      "end_ms": 380,
      "conf": 0.62
    },
    {
      "w": "c",
      "start_ms": 700,
      "end_ms": 860,
      "conf": 0.6
    },
    {
      "w": "close",
      "start_ms": 1100,
      "end_ms": 1450,
      "conf": 0.86
    },
    {
      "w": "this",
      "start_ms": 1500,
      "end_ms": 1600,
      "conf": 0.9
    }
  ]
}
```

**5 Mode router**

```json
{
  "type": "mode.decision",
  "v": 1,
  "t_ms": 313355,
  "utterance_id": 43,
  "snapshot_id": 905,
  "mode": "command",
  "normalized_text": "close this",
  "checks": {
    "known_phrase": true,
    "valid_in_state": true,
    "said_alone": true,
    "confident": true
  },
  "dictation_style": "clean"
}
```

**6 Command engine = Part 2 output**

```json
{
  "type": "intent",
  "v": 1,
  "t_ms": 313356,
  "intent_id": 303,
  "utterance_id": 43,
  "snapshot_id": 905,
  "source": "speech",
  "kind": "command",
  "action": "close_window",
  "target": {
    "control_id": "c1",
    "name": "Report.docx - Word",
    "control_type": "Window",
    "app": "Word"
  },
  "args": {
    "matched_phrase": "close <this>",
    "match_score": 1.0
  },
  "confidence": 0.81,
  "t_start_ms": 311200,
  "t_end_ms": 311700
}
```

*Next:* Part 4: 0.81 is between 0.6 and 0.85, so it asks "Close Report.docx?" first.

### Example D: List command: "start numbered list" while dictating in Word

Screen snapshot Part 2 uses (from Part 3, or the fake):

```json
{
  "type": "screen.snapshot",
  "v": 1,
  "t_ms": 320010,
  "snapshot_id": 906,
  "focused_app": {
    "process": "WINWORD.EXE",
    "name": "Word",
    "window_title": "Report.docx - Word"
  },
  "focused_field": {
    "name": "Page 1 content",
    "control_type": "Document",
    "kind": "rich_text",
    "is_password": false
  },
  "list_state": "none",
  "controls": [
    {
      "id": "c1",
      "name": "Report.docx - Word",
      "control_type": "Window",
      "automation_id": "WordMainWindow",
      "rect": [
        0,
        0,
        1920,
        1080
      ],
      "patterns": [
        "window"
      ],
      "enabled": true
    },
    {
      "id": "c2",
      "name": "Bold",
      "control_type": "Button",
      "automation_id": "Bold",
      "rect": [
        300,
        90,
        28,
        28
      ],
      "patterns": [
        "toggle"
      ],
      "enabled": true
    },
    {
      "id": "c3",
      "name": "Page 1 content",
      "control_type": "Document",
      "automation_id": "Body",
      "rect": [
        400,
        200,
        1100,
        800
      ],
      "patterns": [
        "value",
        "scroll"
      ],
      "enabled": true
    }
  ]
}
```

**1 Audio capture**

```json
{"type": "audio.chunk", "v": 1, "t_ms": 320004, "chunk": 3334, "sample_rate": 16000, "channels": 1, "samples": 1536, "format": "float32"}
```

**2 Activation**

```json
{"type": "activation.start", "v": 1, "t_ms": 320100, "utterance_id": 44, "source": "push_to_talk", "preroll_ms": 2000, "profile": "default"}
```

**2 Activation (VAD)**

```json
{"type": "vad.score", "v": 1, "t_ms": 320260, "utterance_id": 44, "prob": 0.96}
```

**4 Recognition (partial)**

```json
{"type": "speech.partial", "v": 1, "t_ms": 320600, "utterance_id": 44, "text": "start numbered"}
```

**3 End-of-speech**

```json
{"type": "utterance.end", "v": 1, "t_ms": 321500, "utterance_id": 44, "reason": "key_released", "silence_ms": null, "audio_ms": 1400}
```

**4 Recognition (final) = Part 1 output**

```json
{
  "type": "speech.final",
  "v": 1,
  "t_ms": 321640,
  "utterance_id": 44,
  "activation": "push_to_talk",
  "end_reason": "key_released",
  "profile": "default",
  "audio_ms": 1400,
  "model": "moonshine-v2-small-int8",
  "text": "start numbered list",
  "confidence": 0.95,
  "latency_ms": 140,
  "words": [
    {
      "w": "start",
      "start_ms": 150,
      "end_ms": 420,
      "conf": 0.96
    },
    {
      "w": "numbered",
      "start_ms": 450,
      "end_ms": 820,
      "conf": 0.94
    },
    {
      "w": "list",
      "start_ms": 850,
      "end_ms": 1100,
      "conf": 0.95
    }
  ]
}
```

**5 Mode router**

```json
{
  "type": "mode.decision",
  "v": 1,
  "t_ms": 321645,
  "utterance_id": 44,
  "snapshot_id": 906,
  "mode": "command",
  "normalized_text": "start numbered list",
  "checks": {
    "known_phrase": true,
    "valid_in_state": true,
    "said_alone": true,
    "confident": true
  },
  "dictation_style": "clean"
}
```

**6 Command engine = Part 2 output**

```json
{
  "type": "intent",
  "v": 1,
  "t_ms": 321646,
  "intent_id": 304,
  "utterance_id": 44,
  "snapshot_id": 906,
  "source": "speech",
  "kind": "command",
  "action": "list_start",
  "target": {
    "control_id": "c3",
    "name": "Page 1 content",
    "control_type": "Document",
    "app": "Word"
  },
  "args": {
    "list_type": "numbered",
    "marker": "1. ",
    "new_list_state": "numbered"
  },
  "confidence": 0.95,
  "t_start_ms": 320250,
  "t_end_ms": 321200
}
```

*Next:* Part 4: types "1. ", which Word turns into a real list; "next item" is now valid because list_state is numbered.

### Example E: Unclear target: "click sent" matches both Send and Sent Items

Screen snapshot Part 2 uses (from Part 3, or the fake):

```json
{
  "type": "screen.snapshot",
  "v": 1,
  "t_ms": 402000,
  "snapshot_id": 910,
  "focused_app": {
    "process": "OUTLOOK.EXE",
    "name": "Outlook",
    "window_title": "Re: Quarterly review - Message"
  },
  "focused_field": {
    "name": "Message body",
    "control_type": "Document",
    "kind": "rich_text",
    "is_password": false
  },
  "list_state": "none",
  "controls": [
    {
      "id": "c1",
      "name": "Send",
      "control_type": "Button",
      "automation_id": "SendButton",
      "rect": [
        12,
        140,
        64,
        56
      ],
      "patterns": [
        "invoke"
      ],
      "enabled": true
    },
    {
      "id": "c2",
      "name": "Attach File",
      "control_type": "Button",
      "automation_id": "AttachFile",
      "rect": [
        90,
        140,
        72,
        56
      ],
      "patterns": [
        "invoke",
        "expand_collapse"
      ],
      "enabled": true
    },
    {
      "id": "c3",
      "name": "Sent Items",
      "control_type": "TreeItem",
      "automation_id": "Folder_SentItems",
      "rect": [
        8,
        420,
        180,
        28
      ],
      "patterns": [
        "selection_item"
      ],
      "enabled": true
    },
    {
      "id": "c4",
      "name": "Message body",
      "control_type": "Document",
      "automation_id": "Body",
      "rect": [
        200,
        300,
        900,
        500
      ],
      "patterns": [
        "value"
      ],
      "enabled": true
    }
  ]
}
```

**1 Audio capture**

```json
{"type": "audio.chunk", "v": 1, "t_ms": 402004, "chunk": 4188, "sample_rate": 16000, "channels": 1, "samples": 1536, "format": "float32"}
```

**2 Activation**

```json
{"type": "activation.start", "v": 1, "t_ms": 402100, "utterance_id": 45, "source": "push_to_talk", "preroll_ms": 2000, "profile": "default"}
```

**2 Activation (VAD)**

```json
{"type": "vad.score", "v": 1, "t_ms": 402260, "utterance_id": 45, "prob": 0.96}
```

**4 Recognition (partial)**

```json
{"type": "speech.partial", "v": 1, "t_ms": 402600, "utterance_id": 45, "text": "click"}
```

**3 End-of-speech**

```json
{"type": "utterance.end", "v": 1, "t_ms": 403300, "utterance_id": 45, "reason": "key_released", "silence_ms": null, "audio_ms": 1200}
```

**4 Recognition (final) = Part 1 output**

```json
{
  "type": "speech.final",
  "v": 1,
  "t_ms": 403445,
  "utterance_id": 45,
  "activation": "push_to_talk",
  "end_reason": "key_released",
  "profile": "default",
  "audio_ms": 1200,
  "model": "moonshine-v2-small-int8",
  "text": "click sent",
  "confidence": 0.9,
  "latency_ms": 145,
  "words": [
    {
      "w": "click",
      "start_ms": 110,
      "end_ms": 400,
      "conf": 0.95
    },
    {
      "w": "sent",
      "start_ms": 460,
      "end_ms": 800,
      "conf": 0.84
    }
  ]
}
```

**5 Mode router**

```json
{
  "type": "mode.decision",
  "v": 1,
  "t_ms": 403450,
  "utterance_id": 45,
  "snapshot_id": 910,
  "mode": "command",
  "normalized_text": "click sent",
  "checks": {
    "known_phrase": true,
    "valid_in_state": true,
    "said_alone": true,
    "confident": true
  },
  "dictation_style": "clean"
}
```

**6 Command engine = Part 2 output**

```json
{
  "type": "intent",
  "v": 1,
  "t_ms": 403452,
  "intent_id": 305,
  "utterance_id": 45,
  "snapshot_id": 910,
  "source": "speech",
  "kind": "clarify",
  "action": "ask_user",
  "target": null,
  "args": {
    "question": "Send, or Sent Items?",
    "options": [
      {
        "control_id": "c1",
        "name": "Send",
        "match_score": 0.75
      },
      {
        "control_id": "c3",
        "name": "Sent Items",
        "match_score": 0.72
      }
    ]
  },
  "confidence": 0.9,
  "t_start_ms": 402210,
  "t_end_ms": 402900
}
```

*Next:* Part 4 / Feedback: asks the question through the screen reader; the answer comes back as a new utterance.

### Example F: a cough, no words

```json
{"type": "speech.no_speech", "v": 1, "t_ms": 500480, "utterance_id": 46, "audio_ms": 380, "activation": "hands_free", "end_reason": "silence"}
```

*Next:* Part 2 ignores it; if these are frequent, the voice-detection threshold is too low.
