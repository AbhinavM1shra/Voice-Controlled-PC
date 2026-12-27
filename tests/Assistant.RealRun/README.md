# The real run

The whole app, with its bar, cards and panel, hears voices of Windows and really clicks and types, in a small window of our own (`tests/Assistant.TestWindow`). Nearly all other tests only look at what it would do.

```
dotnet build tests/Assistant.RealRun -p:ArtifactsPath=C:/…/logs/real/build -p:UseArtifactsOutput=true
logs/real/build/bin/Assistant.RealRun/debug/Assistant.RealRun.exe logs/real/run abc 10
```

The rows are letters: `a` dictation, `b` "scratch that", `c` "click Bold", `d` numbers, `e` "click this", `f` the question before Send, `g` "stop" while it types, `h` the panel, `i` the marks, `j` clicks on the bar and a card in between, `k` "scratch that" and "undo" after typing by hand, with the cursor moved, and in another box. `l` a longer request, off and then on, with a stand-in for the language model. `m` short texts in a box that handles its keys slowly. `watch` does nothing, `x` puts another window in front. What was tried is in `results.tsv` in the folder. With `1 rounds` at the end each row has its turn once, and then all again. It stops when the battery is below 30%.

`Assistant.RealRun.exe typing` needs neither voices nor models: in half a minute it types short texts into a quick box and into slow ones, and takes them back.

**It takes the mouse and the keyboard, so nobody should use the PC meanwhile.** It can only do something in the test window: `src/Assistant.Act/Platform/Fence.cs` looks again before each key and each click. When another window is in front, when somebody uses the mouse or the keyboard, or when the screen is locked, it stops at once (exit code 3). It never opens the microphone or the camera, and `%LOCALAPPDATA%\VoiceAccess` is not touched.
