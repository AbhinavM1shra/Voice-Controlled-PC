# Brief for Claude Code: the rest of stage 7 (Setup.exe, updates, removing)

Written 24 Dec 2026, from `ui-stage-7` at 455f34e5. The PC check, the downloader and a published copy are done. Missing: an installer, updates,
and removing the app. Work on a new branch **`ui-stage-7b`**, made from `ui-stage-7`. One commit for each step, with tests, all green.

`docs/fixes-1-brief.md` is for later. **Do not start it**, and do not fix those things on the way.

## What Krish allows for this stage

- The NuGet package **Velopack 1.2.161** (MIT, no dependencies) in `Assistant.App`, and the tool **`vpk` of the same version**, in a tool manifest in this
  repository, not for the whole PC. If `vpk` needs an older .NET than this PC has, let it roll forward; install no other .NET.
- **Not allowed yet: installing anything on this PC.** It is probably a laptop of his company, so IT has to agree first. Build Setup.exe, but never run it, and never
  run the installed form of the app. Do not write to Windows' start list or the list of installed apps. Never try to get round a block of the company's security.

Read Velopack's own documentation (docs.velopack.io) before you use it, and do what it says where this brief is wrong.

## Rules

- Never push, merge, or change `main`, `vision-lane`, `VoicePc.*`, `external/` or `data/commands.yaml`.
- **`%LOCALAPPDATA%\VoiceAccess` holds Krish's own words and settings. Never write to it, and never delete anything in it.** This stage builds code that deletes
  folders, so this is the most important rule here.
- Run the app only with `--no-act`, and never turn on the camera. That counts for the installed copy, too.
- Nothing is uploaded, and no update or download address goes into the code. Nothing is signed yet.
- What is built goes under `logs/` (git ignores it), below 5 GB. No spoken words in logs or git.
- If something is unclear, choose what is easiest to undo, and write it in the report.

## Step 1: one name, and folders of its own

Today an installed copy keeps everything in `%LOCALAPPDATA%\VoiceAccess`, the same folder as Krish's copy from the repository. Then a test install
would change his settings, and removing it would delete his words. So first:

1. One ID in one place, next to `AppInfo.Name`: `VoiceControlTest`. The shown name of the test app is "Voice control (test)". Both will change later.
2. An installed copy uses:

| Folder | Holds |
|---|---|
| `%LOCALAPPDATA%\VoiceControlTest` | the app. Only Velopack writes here |
| `%LOCALAPPDATA%\VoiceControlTestData\user` | settings, words, profile, activity |
| `%LOCALAPPDATA%\VoiceControlTestData\models` | models |
| `%LOCALAPPDATA%\VoiceControlTestData\logs`, `cache` | logs, and what OpenVINO makes |

3. A copy from the repository and the console stay exactly as they are. "Start with Windows" gets the ID as its name in Windows' list.
4. A test that an installed copy never uses a path in `VoiceAccess`. Look for every place that uses `UserFile.DefaultFolder`.
5. The installed copy and the repository's copy still never run together (`OneCopy`, the talk key, the model server's port).

## Step 2: Setup.exe

1. Velopack's start-up line is the very first thing in `Startup.Main`, before the options are read: Velopack starts the program with options of its own.
2. The version is in one place, and starts at 0.1.0.
3. `scripts/make-setup.ps1 -Version 0.1.0` publishes a Release copy with everything it needs, and makes Setup.exe in `logs/setup/`. For this user only, no
   administrator, a shortcut in the Start menu, none on the desktop. Leave a clear place for signing.
4. The small face and hand models go into the setup file, with their licences on the About page. The speech model and longer requests do not.
5. Report the size of Setup.exe, how long it installs, and how long until the first window.

## Step 3: models from a folder

There is no address to download from yet. So that another PC can be tried at all:

1. Where a model is missing (set-up, Features, Home), a button **"Get from a folder"** next to "Coming later". The user picks a folder, for example on a USB stick. The app looks
   for the files of `FeatureList`, copies them with the same progress, pause, size and SHA-256 checks as a download, and never changes the source.
2. Wrong or missing files: say which one, in one short sentence.
3. `scripts/make-test-kit.ps1` makes `logs/test-kit/` with Setup.exe, a folder `models` with the speech model, and `Read me first.txt`: at most 12 short lines
   for Krish. It has to say what to click when Windows warns about an unknown publisher, and that a PC of the company may block it, and that IT decides then.

## Step 4: updates

Design: `design/ui-v8/settings/10-updates` and the new folder `design/ui-v8/updates` (12 screens; the pictures show the part from 420 to 1020 px, the numbers in the layout
files count from the left edge of the whole screen). The windows know updates only through an interface in `Engine/`, with a pretend one for tests.

1. **Where from:** one place in the code, `UpdatePlace.Ours`, empty for now. Then the rows say "Coming later", as today. For tests, the test app also takes a folder on this PC, but no other address.
2. **Check** at the start and as often as the page says (every 6 hours at first). Without internet: quiet, and try again later. "Check now" says what happened, with card 06 when it fails.
3. **Update automatically** downloads quietly and installs at the next start. "Restart now" installs at once. The app **never restarts by itself**. After 3 days it asks once.
4. **Before installing:** the engine is stopped, microphone and camera are off, the model server has ended, and settings are saved. Not while something is being typed, done or asked.
5. **Afterwards:** card 03 "What's new", from a text in the package.
6. **Try new versions early** uses a second channel, `beta`. **Ask before big downloads** counts for models over 100 MB, or when Windows says that the connection is metered.
   **Update checks** on the page Privacy: off means that nothing is ever asked on the internet.
7. **A version that doesn't start:** after two failed starts, the version before comes back, with card 07. If Velopack can't do this in a simple way, build what is safe and say what is missing.
8. `settings.json` gets a version number. A newer app keeps a copy of the old file before it changes it.
9. The status bar's look is stage 6. Screens 01, 02, 05, 08 and 09 are on the bar: show their words with today's bar, and put their buttons on the page Updates and in the icon's menu. Build 03, 04, 06, 07, 10
   and 12 as cards that never take the focus by themselves. Screen 11 exists already as "Save a report"; leave "Send" out.

## Step 5: removing it

1. "Remove" on the page Updates opens card 12. With "Keep my words and settings for next time" the folder `user` stays. Models, logs, cache and the app go in both cases.
2. Removing it from Windows Settings deletes everything. Velopack gives that step 30 seconds and no window.
3. The code that deletes works from a fixed list of folders under `%LOCALAPPDATA%\VoiceControlTestData`. It refuses any other path, follows no links, and never deletes models that the user added or that
   lie in a folder the user has chosen, except files that the app itself has put there. Test all of that with made-up folders.
4. The entry in Windows' start list goes, too. The app, the model server and the camera are ended first.
5. Card 10, "Free up space", with the real sizes.

## Step 6: try it for real. **Skip this step until Krish says that IT agrees, or names another PC**

Until then: test as much as you can with made-up folders, Velopack's own test locator and stand-ins for the registry. Put the list below into `docs/stage-7-report.md` as
"Not tried yet", and leave out in step 2 the times that need an installation.

When it is allowed: Krish's own app is closed. If it runs, wait with this step, and do not end it.

Before: write down what is in `%LOCALAPPDATA%` (names only), in Windows' start list, in the list of installed apps and in the Start menu, and the size, date and hash of each file in `%LOCALAPPDATA%\VoiceAccess`.
First find out how Setup.exe can install without starting the app, because the app may only start with `--no-act`.

1. Install 0.1.0. Get the speech model from the test kit's folder. Play recordings into it, or say what stops you from doing that in a Release copy.
2. Turn "Start with Windows" on, look at the list, and turn it off.
3. Update to 0.1.1 from a folder. Settings, words and models are still there. What's new appears.
4. Make a 0.1.2 that ends at once, and see that 0.1.1 comes back.
5. Remove it and keep the words. Install again: they are there. Run Setup.exe again over the installed copy: models and words stay.
6. Remove everything. Compare with the list from before: nothing is left, nothing of ours runs, port 8000 is free, and **no file in `VoiceAccess` has changed**.

If this stops in the middle, remove the test app before you do anything else.

## The end

All tests green. Update the README of `Assistant.App`. Make the test kit once more from the last commit. Then write `docs/stage-7-report.md`, on one page: what works, sizes and times, what is not done and why, what Krish has to
decide, and 5 to 8 things he should try by hand, the most important first. Then stop.
