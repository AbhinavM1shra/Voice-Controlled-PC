# Questions from the night of 24 December 2026

Nobody could answer, so I chose what is easiest to undo. For each: the question, what I chose, and what it takes to change it.

## Part 0

1. **Your own app was running the whole time** (started 01:10 with `scripts\app.ps1`). I did not stop it. So I built into
   `logs/overnight/build`, and tested the app inside a test program and not as the second copy of the real one. To change: quit
   your app, and everything can be run the usual way.

## Part A

2. **Dictation off: what counts as typing?** I took "nothing is typed by voice" literally: longer requests that type something
   ("open Notepad and write hello") stop with the same message, too. To change: one condition in
   `UnderstandPipeline.Types`.
3. **Lists by voice off** also turns off lists that are only spoken ("one milk, two eggs"), because they would surprise somebody
   who has turned lists off. To change: remove `ListsEnabled` from `FeatureChoices.In`.
4. **"Point and say click this" is on at first**, as in the design. It costs about 1% of one processor core: the window is only
   read when somebody begins to speak. To change: the first value of `VoiceSettings.ClickThis`.
