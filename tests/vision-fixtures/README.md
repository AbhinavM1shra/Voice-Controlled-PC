# Vision lane replay fixtures (Step 8)

Streams recorded with `--gesture-record` (`demo/output/vision/<session>-stream.jsonl`), copied here
as `<name>-stream.jsonl`, are replayed by `Step8Tests` through the face and hand gesture state
machines with the settings in `data/understand.yaml` and `data/gestures.yaml`. The events must
match the lines for that stream in `expected-events.jsonl` (one JSON object per line:
`stream`, `t_ms`, `gesture`, `outcome`, `reason`, `action`). It starts empty.

A stream holds numbers only: presence, head angles, the 52 blendshape scores, the hand's class,
scores and pinch, whether someone was speaking, the switches and the cursor. Never an image and
never landmarks. Look through a stream before adding it all the same.

To add a stream: copy it here, then run the replay test once with `VISION_ACCEPT=1` set; it
writes the stream's events into `expected-events.jsonl`. Read them (they should be the gestures
made while recording) and commit both files.

```powershell
$env:VISION_ACCEPT = "1"; dotnet test tests/Assistant.Vision.Tests --filter "FullyQualifiedName~Step8Tests"; Remove-Item Env:VISION_ACCEPT
```
