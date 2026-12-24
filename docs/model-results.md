# The language model on this PC, measured

25 December 2026, 02:13 to 02:28, at commit `d50e2be`. For Krish and Abhinav. Only the planner was asked, on saved screens: nothing was clicked or typed.

**In short:** Qwen3-4B int8 plans clearly better than int4, and is just as fast. int4 needs 1.8 GB less.

| | **Qwen3-4B int8** | **Qwen3-4B int4** |
|---|---|---|
| Right answers, all 780 | **664 (85%)** | 518 (66%) |
| `planner-bench.yaml` (160 sentences × 3) | 417 of 480 (87%) | 313 of 480 (65%) |
| `planner-fresh.yaml` (82 × 3) | 203 of 246 (83%) | 165 of 246 (67%) |
| `planner-web.yaml` (18 × 3) | 44 of 54 (81%) | 40 of 54 (74%) |
| Sentences right all three times | 219 of 260 (84%) | 151 of 260 (58%) |
| Same plan all three times | 254 of 260 (98%) | 161 of 260 (62%) |
| Time for a new sentence: middle, slowest 5% | **0.49 s**, over 1.4 s | 0.55 s, over 1.8 s |
| The same sentence again, right after it | 0.29 s | 0.31 s |
| Memory of the server, at most | 5.0 GB | 3.2 GB |
| Until the server answers | 18 s | 13 s |
| Size on the disk | 4.1 GB | 2.3 GB |

- **The time for a new sentence is the one that counts.** The bench asks each sentence three times in a row, and the server remembers the last one. So the times that the bench itself prints (0.35 s) are too good.
- **int4 varies**: for 4 of 10 sentences it gave another plan the second or third time.
- **What int8 gets wrong most**: windows that are minimized (53% right), and remarks that are no command (58%). "Can you believe how bright it is outside" set the brightness to 100%.
- **Not measured**: pictures of the window (only Qwen3.5-4B can do that), and whole tasks on a real desktop.
- For comparison, Abhinav's numbers for **Qwen3.5-4B** in `docs/goal-lane.md`, one round each and at another commit: 146 of 160 and 76 of 82.

**The PC:** Intel Core Ultra 7 258V with Arc 140V graphics (driver 32.0.101.6326), 32 GB, plugged in. OpenVINO Model Server 2026.5.0. Settings as in `data/understand.yaml`: planner v2, temperature 0, no thinking. Nothing else was built or tested meanwhile.

## The same with another model

The commit is only on Krish's PC so far, so it has to be pushed to a branch first. `planner-web.yaml` is not in `main`.

In a first window, the server. For Abhinav's model it is `-Model Qwen35`; here it was `Qwen3Int8`, and then `Qwen3` for int4:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\ovms-gpu.ps1 -Model Qwen35
```

In a second window, one after the other:

```powershell
dotnet run -c Release --project src\Assistant.Bench -- planner --cases planner-bench.yaml --repeat 3 --label qwen35-bench
```
```powershell
dotnet run -c Release --project src\Assistant.Bench -- planner --cases planner-fresh.yaml --repeat 3 --label qwen35-fresh
```
```powershell
dotnet run -c Release --project src\Assistant.Bench -- planner --cases planner-web.yaml --repeat 3 --label qwen35-web
```

The memory, right after the last one:

```powershell
Get-Process ovms | ForEach-Object { "{0:0} MB" -f ($_.PrivateMemorySize64 / 1MB) }
```

On Krish's PC it was the same, with `-Model Qwen3Int8` and `-Model Qwen3`, labels that begin with `n3-Qwen3Int8-` and `n3-Qwen3-`, and the bench built once before instead of `dotnet run`. The memory was looked at every 10 seconds.

Ctrl+C in the first window stops the server. The results are in `logs\bench\planner-<label>.md`, and each answer is one line in the `.jsonl` next to it. For the time of a new sentence take the `ms` of every third line, beginning with the first. **Never use the modes `desktop` and `goals`: they act on the real desktop.**
