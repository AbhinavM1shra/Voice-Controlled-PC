# Brief for Claude Code: the night of 24 December 2026

Written 24 Dec 2026, from the code on `ui-stage-4` at "Pages step 8". Krish is asleep, so nobody can answer you. There are
five parts, for about six to seven hours. Each part has its own branch, made from the one before.

| Part | What | Branch |
|---|---|---|
| 0 | The real app, tested with recordings instead of a microphone | `ui-stage-4b` |
| A | Features, Face and hands, Permissions and Privacy work for real | `ui-stage-4b` |
| B | Set-up works for real | `ui-stage-5` |
| C | PC check, downloads, and a copy that runs outside this folder | `ui-stage-7` |
| D | Review, and a long run | `ui-stage-7` |

## Rules for the night

1. **Never wait for an answer.** When something is not clear, choose what can be undone most easily, go on, and write it in
   `docs/overnight-questions.md`: the question, what you chose, and what it would take to change it.
2. **Keep notes of where you are** in `logs/overnight/progress.md`: after each step the time, what is done, what is next, and
   what you must not forget. When your memory of this session gets shorter, read this brief and that file again. Read the
   part again before you begin it.
3. **After each step:** build, all tests green, commit. If a step can't be made green in about 45 minutes, put the code back
   to the last commit, write down why, and go on with the next step that doesn't need it.
4. **Never:** push, merge, change `main` or `vision-lane`, rewrite or delete commits, or change `VoicePc.*` or `external/`.
   What you need from there goes in `docs/requests-for-voicepc.md`.
5. **Whenever you run the app or the console, use `--no-act`.** Do not turn on the camera, also not to test it.
6. **Krish's own files stay as they are:** use `--user-folder` with a folder under `logs/overnight/` for every run. Never write
   to `%LOCALAPPDATA%\VoiceAccess`.
7. **Leave this PC as it is.** Nothing goes into Windows' start-up list, the registry, the power or privacy settings, or other
   folders of the user. Nothing is installed. Nothing is deleted except files you made tonight. The models in `models/`, in
   `%USERPROFILE%\models` and in `%USERPROFILE%\ovms` are only read. Tests for these things use stand-ins.
8. **No downloads**, with one exception: Microsoft's .NET runtime pack from nuget.org, for part C step 5. No other new packages.
9. **Spoken words** go only into the files in the user's folder that this app already has, or that this brief names. Never into
   a log or git.
10. Stop only programs that you started. Before you end: nothing of ours is running, and port 8000 is free. Keep what you
    write under `logs/` below 5 GB.
11. Show nothing as real that is not. `--pretend`, `--screen` and `--screens` look as they do today.
12. **Quality before speed.** Finishing parts 0, A and B well is a good night. Don't begin a new step after 08:30. Then do
    "The end", at the bottom.

As before: the UI thread and the engine never wait for each other; the windows know the engine only through the interfaces in
`Engine/`; every new control has a name, works by keyboard and can be clicked by voice; leave `demo/output` and
`tools/slm-dataset` alone, and add files by name.

---

# Part 0: test the real app without a person

Nobody has spoken to the new app yet. Everything tonight builds on it, so find out first whether it works.

1. **A way to play recordings into the app.** Today `--wav` has no bar, no talk key and ends the program. Add a Debug-only
   option `--play <file or folder>`: the real app, with its window, bar and pages, gets the sound of these files instead of the
   microphone, one after the other, and stays open. `Assistant.Speech.VoicePc` may change for this.
2. **Play it and check.** Use recordings that `tools/console-check` uses. Compare with what the console makes of the same
   files: the same words, and the same decisions. Check that Home, the bar, Activity and "Pause" show the right thing, also
   after a restart of the engine, with the bar hidden, and with another talk key.
3. Fix what you find, each in a commit of its own, with a test.
4. Small fix: the window "Choose the talk key" is a little too low, so it shows a scroll bar.

---

# Part A: Features, Face and hands, Permissions, Privacy

## Step 1: Features

| Row | What it does |
|---|---|
| Sizes | The real size on disk of each part |
| Dictation | Off: nothing is typed by voice. "Dictation mode" and "type …" answer: "Dictation is off. You can turn it on in Features." |
| Point and say "click this" | With Face and hands off, on means `--gesture=mouse`, which needs no camera and no models. With Face and hands on, it turns the pointing phrases on or off |
| Lists and bold by voice | Off: those commands don't match, and "What can I say" leaves them out |
| Smart steps | If the code has no difference between this and "Longer requests", hide the row |
| Longer requests version, Where they're kept, Remove | Part C |

## Step 2: Face and hands

- **Camera:** a list of the cameras, read without opening one. `gesture.camera.name` takes a part of a name. A camera that is
  missing: use the front one and say so.
- **Turn off when no one's there:** `idle_off_minutes`, 5 or never.
- **Show what the camera sees:** the existing `LiveWindow`, opened and closed while it runs.
- **Point with your head, Face gestures, Hand gestures:** three switches that can each be off alone. Today `GestureMode` joins the
  first two, so the lane needs a finer choice. All three off is the same as Face and hands off.
- **Click by holding still:** `dwell`. **Steadiness:** 0 to 100 is `pointer.steadiness` 0 to 1.
- **Set up again:** starts `calibrate`.
- Use what can change while it runs. Only the rest restarts the engine.

## Step 3: Change gestures

- Each gesture in the list can be on or off, in `VisionLane` and not only on the page. Off means that it is never recognised as a
  command, and the bar doesn't mention it.
- In the app the six from the design are on at first: smile, eyebrows, thumbs up, thumbs down, one finger, three fingers. The
  console stays as it is.
- "Put back as they were" goes back to those six.
- If a line on the page is not what the code does, change the words, not the code.
- Test with recorded or made-up points, as the tests of the vision lane do.

## Step 4: Permissions

- **Microphone and Camera:** what Windows really says, read without opening either: allowed, blocked by the user, or blocked by
  the company. "Change" opens the right page of Windows Settings.
- **Click and type in other apps:** "Allowed, but not in windows that run as administrator". No "Change" there.
- **When Windows asks for permission:** the whole card stays "Coming later".
- **It always asks you first:** compare each line with `SafetyGate`, `risk_words` and the thumbs-up rule, and make the words true.
  There is no switch to turn this off.

## Step 5: Privacy

- **What it did** and **Words you correct** are the same settings as in Activity and Dictation. A change on one page shows on the
  other.
- **Recordings of your voice:** hide the row. The app makes none.
- **Help us improve:** stays off and "Coming later".
- **Save a copy:** a zip where the user wants it, with settings, words, fixes, short names, phrases and the kept activity list. No
  calibration and no logs.
- **Forget everything it learned:** says what goes, asks, and then empties words, fixes, phrases, short names, activity, the
  calibration, and what "type that again" remembers, also in the running engine. The settings stay.

## Step 6: Home and the rest

- **Check again:** looks at the microphone, the talk key, the language model when it's on, and the camera's permission. It says
  each result in a few words. The engine already has checks for after sleep; use them.
- **Use your face and hands, Set up:** opens the page Face and hands until part B is done.
- **About:** the real version, and the licences of the models and libraries. Parakeet's licence (CC BY 4.0) asks for the name.
- Tests, pictures of the four pages in light and dark, README.

---

# Part B: set-up for real

The 26 pages and 10 problem pages exist with pretend data. Now they do what they say. The order and look stay as in the design.

## Step 1: when it opens, and leaving it

- It opens by itself when the user's folder has no finished set-up. After that, never by itself. Home opens single pages again.
- It can be closed at any time and says: "You can finish this later." The app then works with what is there. The next start opens
  it at the same page.
- `--skip-set-up` for tests. What was chosen is saved after each page, in one file of its own with a version number.
- Works from the first to the last page with only the keyboard, and with a screen reader.

## Step 2: profile

- One profile on this PC: a name, an ID, a random number for later, and a password kept only as a salted slow hash (PBKDF2 with
  SHA-256 and 600,000 rounds or more). Never the password itself, and never in a log, an error or a test file.
- Wrong password, not on this PC, stay signed in (on at first), sign out, change the name and password, delete the profile.
- Forgotten password: Windows confirms the user (`UserConsentVerifier`), then a new one. Test it with a stand-in.
- Under the password box, one honest line: "This keeps your words apart from other people's on this PC. Anyone who can use your
  Windows account can still open the files."
- "Sync" stays "Coming later". Home greets with the name. The page "Your profile" works.

## Step 3: this PC and features

- The PC check looks at the real things: Windows, processor, graphics and AI chip, memory, free space, microphone and camera
  there or not. It takes a few seconds and opens neither.
- Choose features: what this PC can't do is off and says why. Use the table in part C step 1.
- Installing: what is already on this PC is found and shown as ready. What is missing says "Coming later" until part C, and set-up
  goes on.

## Step 4: privacy, words, apps, permissions

- They set the same settings and lists as the pages of the app. Nothing that is made up is filled in: no "Priya" and no sample words.
- Keeping the activity list is off at first, here too.
- Apps come from the app index, the ones used most by everyone first (browser, mail, Word, Excel, Teams), if they are there.
- Permissions shows what Windows says and opens Windows Settings when something is blocked. "Start with Windows" and the page about
  Windows' own messages say "Coming later". A page where nothing can be chosen is left out.

## Step 5: tests

- Microphone: level, and the words it heard. Talk key: held, let go, and tapped twice. Typing: a test sentence into a box on the page.
- Camera: written and tested with stand-ins. Krish tries it.
- Each has its problem page, and a way on when it doesn't work.

## Step 6: practice

- The practice pages use the real engine on their own page only: "click Bold", numbers, "click this", dictation into the box, and
  saying yes. What is said for practice must never do something in another window, so the engine gets a mode in which only this
  window can be the target.
- They say what was heard, and what to try when it was something else. Skipping is always possible.
- Test them with `--play` from part 0, as far as there are recordings, and with typed words for the rest.
- "Practise again" on Home opens them.

## Step 7: the whole way

- One automatic test goes through all of set-up with stand-ins, one through each problem page, and one that stops in the middle and
  goes on after a restart.
- Pictures of every page from the real app, light and dark, compared with the design. README.

---

# Part C: PC check, downloads, and running outside this folder

No installer, no signing and no update service tonight: they need the app's name and a decision about who ships it.

## Step 1: which PC can do what

- `PcCheck`: a class, and the typed command `check pc` in the console. The result can be saved as a file without names of people,
  devices or folders.
- A feature list next to `ModelCatalog`, but in our own project: for each feature its versions, what they need, files, sizes and
  SHA-256. For the language models take sizes and hashes from the files that are on this PC. Starting rules:

| Feature | Version | Needs |
|---|---|---|
| Talking and typing | Parakeet v2 int8 | x64, 8 GB memory, 2 GB free |
| Longer requests | Qwen3-4B int8 | Intel graphics that OpenVINO can use, 32 GB memory, 10 GB free |
| Longer requests, smaller | Qwen3-4B int4 | the same, but 16 GB memory and 6 GB free |
| Face and hands | MediaPipe | a camera, and OpenVINO on the NPU or graphics |

- Tests with made-up PCs: too little memory, no room, no graphics, no camera, a processor for ARM.

## Step 2: the downloader

- Written in C#. Downloads to a temporary name, goes on where it stopped, checks SHA-256, and only then puts the files in place. It
  can pause, and shows size, speed and time left.
- Waits on a metered connection, and asks before more than 100 MB.
- Test it against a small web server of your own on this PC: broken off, slow, wrong hash, wrong size, no room, server gone, two
  at once, and the program ended in the middle. **Do not download real models.**
- The addresses stay in one place, because we will host our own copies.

## Step 3: connect it

- Set-up's "Installing", the four problem pages about it, the card on Home, and in Features: version, remove, move, free up space.
- Remove and move only ever touch files that this app's own downloader has put there. The models of tonight's rule 7 are not that:
  for them the buttons are off, with the text "Added by hand".

## Step 4: Updates page

- **Save a report:** a zip that the user can look into before sending it: version, PC check, settings, and the last errors. No spoken
  words, no names of people or folders. The button says "Save", not "Send".
- The rest stays "Coming later".

## Step 5: a copy that runs somewhere else

- `dotnet publish` of `Assistant.App`, Release, self-contained, win-x64, to `logs/overnight/published`. If the runtime pack can't be
  fetched, publish without it and say so.
- Copy it to a folder outside the repository's structure but still under `logs/overnight/`, start it from another working folder
  with `--no-act` and `--user-folder`, and make it work. Known problems: `ActLog` finds its folder through `Assistant.slnx`, the
  models are looked for upwards, the vision models are looked for in the app's folder, the model server is a script, and port 8000
  is fixed.
- An installed copy keeps logs and models in folders of its own under `%LOCALAPPDATA%`. Decide the names in one place, and show
  them in the report; tonight only test folders are used.
- If port 8000 is busy with something else, take another one.
- **Start with Windows:** write the code and test it with a stand-in. The switch works only in a published copy, and nothing is
  written on this PC tonight.
- Write the size of the published folder and its start time in the report.

---

# Part D: review, and a long run

1. **Read all changes since `ui-stage-3` again as a strict reviewer**: things that can wait for each other, files that two parts write,
   events that are never let go, what happens with an empty or broken file, texts that promise too much. Fix what is a real mistake,
   with a test. Write the rest down.
2. **A long run:** the app with `--play` going round the recordings for 60 minutes, with a restart every 10, the window opened and
   closed, and the bar hidden and shown. Write memory, handles and threads every minute. They may not keep climbing.
3. **The console** behaves as before: `tools/console-check` against the recordings of stage 3.
4. **Texts:** go through every page in the real app. Short, plain words, nothing technical, no made-up numbers or names.

# The end

Write `docs/overnight-report.md`, at most two pages, in plain words:

- What works now that didn't yesterday, part by part, and what was not done and why.
- What Krish must decide, the most important first.
- Tests before and after, start time, memory, and what the long run showed.
- **What Krish should test by hand, at most 15 things, the most important first**, together with the open ones from
  `docs/ui-stage-4-brief.md`. For each: what to do, and what should happen.
- How to go back: the branch and last commit of each part.

Then commit it, check that nothing of ours is still running, and show the report as your last message.
