# Report: the rest of stage 7 (Setup.exe, updates, removing)

24 December 2026, branch `ui-stage-7b`, made from `ui-stage-7`. Steps 1 to 5 are done, one commit each. Step 6 was skipped, as you said: **Setup.exe was built and never
run, and nothing was installed.** Nothing was pushed or uploaded, the camera was never on, and no file in `%LOCALAPPDATA%\VoiceAccess` has changed.

## What works

| Step | Now |
|---|---|
| **1. One name, own folders** | An installed copy is called "Voice control (test)" and keeps everything in `%LOCALAPPDATA%\VoiceControlTestData`. It can't reach your folder `VoiceAccess`; a test holds that. Your copy and the console are where they were |
| **2. Setup.exe** | `scripts\make-setup.ps1` makes it: 146 MB, 353 MB when installed, made in 45 seconds to 2 minutes. For you only, no administrator, Start menu only. The camera's models are in it |
| **3. Models from a folder** | "Get from a folder" in set-up, in Features and on Home, with the checks of a download. `scripts\make-test-kit.ps1` makes the kit for a USB stick: 778 MB |
| **4. Updates** | Looks, gets, installs at the next start or with "Restart now", and goes back when a new version doesn't come up twice. Without an address the page says "Coming later", as before |
| **5. Removing** | "Remove" with "Keep my words and settings", "Free up space" with the real sizes, and the same from Windows Settings |

**Tests:** all 5,507 pass (5,358 before). They use made-up folders, packages and lists; the installer is never started in them.

## What is not done, and why

- **Not tried for real:** everything that needs an installation (the list below). It is tested in parts only.
- **Not signed.** Windows will warn. The place for signing is marked in the script.
- **No addresses** for updates or models. So the checks have only been tried with a folder.
- **Card 04 "Better model ready"** is drawn, but nothing opens it: there is only one speech model, and the engine can't use another one yet.
- **Going back to the old version** works when the new one gets as far as our start code. One that ends before that can't do it, and Velopack has nothing for it.
- **A message from the developers** (screen 08) is only read from a folder, not from an address.
- **Velopack leaves its log behind** after removing: `%LOCALAPPDATA%\velopack\velopack_VoiceControlTest.log`. No words are in it.

## What you must decide

1. **May it be installed on this PC?** Ask IT, or name another PC. Then step 6 can be done.
2. **Where do updates and models live?** Then two lines of code change (`UpdatePlace.Ours`, `DownloadPlace.Ours`). To a web address Velopack
   sends more than the question: the version, the kind of Windows, and a random number that stays the same on that PC. If that is fine, the page Privacy has to say it.
3. **Name, ID, icon and signing.** The app has no icon yet, so Setup.exe shows Velopack's. The ID can't change once people have the app.
4. **Microsoft's C++ runtime.** The camera's library needs three files of it. The script takes them from Windows on this PC. For a real release, take them from Microsoft's package for developers.

## My choices, easy to change

- The Release build was started once, for 20 seconds, without its "installed" mark and with `--no-act`, to see that it starts without .NET. I did not run the installed form.
- "Update checks" off means no question about versions at all, also with "Check now". Models are still only got when you press a button.
- Turning "Try new versions early" off keeps the early version you have until a finished one is newer.
- `settings.json` is version 2 now. **Your own copy will make `settings.v1.json` next to it** the next time you change a setting; that is meant to be so.
- **Don't start the published copy of last night** (`logs\overnight\published`): it still uses `VoiceAccess`. I left it there; the test kit takes its place, so you can delete it.
- While I tried Velopack in a scratch folder, its `Update.exe` started twice. It stopped at once ("not properly installed") and changed nothing; I removed its log.
- One test of the formatter's speed and one of the document tracker failed when the PC was busy. They measure better now; the limit of the first is the same.

## Not tried yet (step 6)

First: `Setup.exe --silent` installs without starting the app, and `VoiceControlTest\current\Assistant.App.exe --no-act` then starts it.

1. Install 0.1.0, get the speech model from the kit, and measure: time to install, time to the first window.
2. "Start with Windows" on and off, and look at the list.
3. Update to 0.1.1 from a folder (`--updates-from`): settings, words and models stay, "What's new" comes.
4. A 0.1.2 that ends at once: 0.1.1 comes back.
5. Remove and keep the words, install again: they are there. **Run Setup.exe over the installed copy: look first whether Velopack calls the "remove" step then.**
6. Remove everything, and compare with the lists from before.

## Try by hand, the most important first

Start your own copy: `powershell -ExecutionPolicy Bypass -File scripts\app.ps1 --no-act --skip-set-up`

| # | Do this | This should happen |
|---|---|---|
| 1 | Look at your words and settings | All as before, from `VoiceAccess` |
| 2 | Updates | "Coming later" at the four rows; "Remove" is off: "Only when it is installed" |
| 3 | Updates, "Free up space", "Look" | A card with the real sizes; "Talking and typing" is needed. Esc closes it |
| 4 | Privacy | "Update checks" says "Coming later" |
| 5 | Read `logs\test-kit\Read me first.txt` | You would know what to do on another PC |
| 6 | Show `logs\test-kit` to IT | They say whether it may be tried, and where |
