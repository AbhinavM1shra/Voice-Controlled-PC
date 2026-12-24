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
5. **Face gestures without pointing by head**: a raised eyebrow then clicks where the mouse is. Before, in the console, a paused
   pointer meant no click at all; there it stays like that. To change: `VisionLane.Handle`.
6. **What the bar says about your hand**: in the app only for gestures that are on, and without numbers ("One finger: point up /
   down to scroll"). The console still says everything.
7. **Saying "dwell on" or "pointer off"** changes it until the next start, but not the switch on the page. To change: the lane
   would have to tell the app, as hands-free does.
8. **"Always asks" on the page Permissions**: the engine asks for *buttons* called Send, Delete, Pay and so on, for closing a
   window or a tab, and for the keys that do the same. "Delete that" about the last dictation does not ask, because it can be
   undone. I changed the page's words to that, and not the engine.
9. **"Forget everything" starts the engine again** (about 5 seconds), because it has some of it in its memory. It also deletes
   files that could not be read and were kept (`.bad`).

## Part B

10. **Set-up opens at your next start**, because your folder has no finished set-up yet. Your settings and words stay as they are.
    You can close it, or start once with `--skip-set-up`. To change: `LiveApp.WantsSetUp`.
11. **"Get started" goes to "Create your profile"** when there is no profile on this PC, and not to "Sign in", where nobody could
    sign in. To change: `RealSetUp.LeaveAsync`, first case.
12. **Signed out, it does not listen** and the main window is closed; only the sign-in opens. So somebody who can't type cannot sign in
    by voice. "Stay signed in" is on at first. To change: `LiveApp.OnProfile`.
13. **While set-up is open, nothing that is said does something in another window**, also on the pages before the practice. "Open Word" is
    understood and praised, but Word is not opened. To change: open the practice only on pages 18 to 24 in `RealSetUp`.
14. **Shortest password: 4 letters.** It only keeps words apart on one PC. To change: `OwnProfile.LeastPassword`.
15. **"Start again" on "Forgot your password?"** deletes the profile, words and activity, but keeps the settings, as "Forget everything"
    does.
16. **Left out in the real set-up**: the page about Windows' own messages, "Play a sound", "Keep recordings of my voice" and "Use my data
    to train your models", because none of them does anything yet.
17. **Everybody's apps**: Edge, Chrome, Firefox → "browser", Outlook → "mail", Word → "documents", Excel → "sheets", Teams → "chat",
    PowerPoint → "slides", if they are there. None is ticked at first. To change: the list `Common` in `RealSetUp`.

## Part C

18. **Where do our own copies of the models live?** Nowhere yet, so the app offers no download: what is missing says "Coming later". The
    address goes in one place, `DownloadPlace.Ours`; every file is at `<address>/<version>/<file>`, and the list with sizes and SHA-256 is
    `FeatureList`. As soon as it is set, all buttons work.
19. **The model server itself (OVMS, 376 MB) is not in the list of downloads.** Longer requests need it, next to the model. It has to
    be hosted, too, or be part of the installer.
20. **"Remove" asks first and "Cancel" is the button for Enter**, as for everything that deletes. For a download the same question has
    "Cancel" as Enter, too. To change: `AskView`.
21. **"Too slow"** means that two short questions take more than 5 seconds. On your PC they take about 1.6. To change:
    `RealSetUp.ShouldTake`.
22. **Another program on port 8000**: the app takes the next free port for its model server (8001 to 8020). A model server that already
    answers there is used, as before.

## Part D

23. **The app's logs have no names of buttons any more** (`act-log.jsonl`, and the camera's log), because a button can be a person's
    chat. The console's logs still have them. If you need them to look for a mistake in the app: `ActLog.KeepsNames` and
    `VisionLog.WithoutNames`.
24. **"Stay signed in" and signing out:** signing out asks for the password at the next start, also with "Stay signed in" on. The switch
    itself stays as you left it.
25. **Set-up's camera page waits 25 seconds** for the first picture before it says that the camera gives none. To change:
    `RealSetUp.LongestCamera`.
