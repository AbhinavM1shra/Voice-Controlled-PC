# Assistant.App: voice control with its windows

The app: its main window and set-up, made from the design in [design/ui-v8](../../design/ui-v8), and voice control
behind them ([Assistant.Engine](../Assistant.Engine)). The voice console runs the same engine, for testing. Not every
page is connected yet: [the brief](../../docs/ui-stage-4-brief.md) says which are.

## Start it

From the folder with `Assistant.slnx`, in PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\app.ps1
```

| Option | What it does |
|---|---|
| `--no-act` | It shows what it would do, and does nothing |
| `--no-slm-start` | It doesn't start the model server for longer requests |
| `--settings <file>` | It keeps the settings in this file, and not in yours |
| `--user-folder <folder>` | It keeps the settings and all your files (below) in this folder. Use it for tests |
| `--play <file or folder>` | Only in a Debug build: it hears these .wav files instead of the microphone, one after the other, and stays open. Everything else is as always, so turn hands-free on, or hold the talk key. With `--play-round` it begins again after the last one. With `--play-new` the value is a folder, and it hears each file that comes into it |
| `--only-in <process>` | Only in a Debug build, with `--play` and `--user-folder`: it really clicks and types, but only in the windows of this program. As soon as another window is in front, or somebody uses the mouse or the keyboard, it does nothing more and ends. `tests/Assistant.RealRun` uses it |
| `--skip-set-up` | Set-up doesn't open by itself, also when it was never finished |
| `--in-background` | No window, only the icon near the clock. Windows starts an installed copy this way |
| `--beside` | For tests, with `--no-act` and `--user-folder`: it starts although another copy runs |
| `--models-from <address>` | For tests: download models from this address, which has to be on this PC |
| `--pretend` | Only the main window, with pretend data: no engine, microphone or saving |

Closing the window only hides it. The app stays near the clock: click its icon to open the window, or right-click it and
choose Quit. Opening the app a second time shows the window of the first. The app and the voice console can't run
together, because both want the talk key and the model server's port: the second one says so and ends.

The status bar is the app's own ([Assistant.Bar](../Assistant.Bar), below). It can be hidden: with its ✕, on the page General, or from the icon's menu. Voice
works without it. Home says when it is hidden or has failed, with a button to show it again. A question, or a warning that something was not done, brings it back. Pause does the same as saying "go to sleep", and Resume the same
as "wake up".

Our own windows can be used by voice like any other app's: "click General", "show numbers", "scroll down", "close this
window" (it hides, after a yes) and "open voice control".

### What the pages change

Everything goes through [LiveSettings.cs](LiveSettings.cs): it saves the setting, gives it to the engine, and says in the row when
something is the matter. Most settings count at once. The rest needs a new start of the engine, about 5 seconds, which waits
until nobody speaks: `VoiceSettings.StartedAs` in [IVoice.cs](Engine/IVoice.cs) says which. Face and hands only starts again for a
face or a hand that it didn't look for before; single gestures, the camera and steadiness count at once.

Setting up face and hands is five pages of set-up (`FaceSetUp/`, `ViewModels/RealSetUp.Face.cs`). They open from "Set up again" on the page Face and
hands, from Home and at the end of set-up. The measuring is the camera lane's own: `IVoice.GuideFace` tells it that these pages are open, and
`IVoice.MeasureFace` asks for one thing. Meanwhile the pointer stays still and gestures are only told to the page. Of the lane's own drawing only the five
dots stay, because they have to be in the corners of the real screen. The voice console still has its own "calibrate".

"Start by itself in a text box" on the page Dictation is `routing.mode_follows_focus` of `data/understand.yaml`, for the app only: its
own switch counts and not the file, which is the console's. Home, set-up and the bar's "What can I say" follow it.

### The status bar and its cards

[Assistant.Bar](../Assistant.Bar) draws the bar, its cards, the lines around buttons of other apps, the camera light, the gesture messages, the panel
with the dictated words and the marks under unsure words. It has a thread of its own and doesn't know the engine: the engine tells it what happens
(the partner's events and those in [Assistant.Bar.Facts](../Assistant.Bar.Facts)), and [OwnBar.cs](Engine/OwnBar.cs) joins the two. Three things must
stay as they are, and tests hold them:

1. **Nothing in it takes the keyboard**, also not when it is clicked. The one exception is the box to type another word in, after a click into it.
2. **Nothing waits for it.** When its thread hangs for 15 seconds or has an error, a new bar takes over; after three of them in ten minutes it says that it can't.
3. **Clicks beside it reach the app below.**

What each state looks like is in one table: [BarTable.cs](../Assistant.Bar/BarTable.cs). The console still uses the partner's bar.

### The dictation panel and the marks

"Show the dictation panel" and "Mark words it's unsure about" on the page Dictation are off at first. With one of them on, the app reads the text box
that was dictated into, to know where the words are now: for five minutes after the last dictation, only while its window is in front, never a password
box, and never while it is paused. The words are in memory only, and go when the app closes or the panel is switched off. It is not the console's
`--feedback`: nothing more is typed, and nothing is written down ([DictatedText.cs](../Assistant.Engine/DictatedText.cs)).

A word is changed by selecting it and typing over it; then the caret goes back. "It misheard me" counts as a correction for "Learn names you correct",
and "I changed my mind" doesn't. The marks need an app that tells where its words are (UI Automation). Where one doesn't, there are none.

What the page Permissions promises is held to what the engine does by a test
([SafetyLinesTests.cs](../../tests/Assistant.Voice.Tests/SafetyLinesTests.cs)). A new package has to be added to
[Licences.cs](ViewModels/Licences.cs), or a test fails.

### Set-up and the profile

Set-up opens by itself until it was finished once, at the page where it was left. It can be closed at any time; Home then has a row
"Finish set-up". What is chosen counts at once, because it changes the same settings and lists as the pages. "Practise again" and
"Set up" on Home open a part of it. [RealSetUp.cs](ViewModels/RealSetUp.cs) says what each page does and where it goes; the design's
version with pretend data is [SetUpViewModel.cs](ViewModels/SetUpViewModel.cs).

While set-up is open, the engine is in practice mode ([Practice.cs](../Assistant.Engine/Practice.cs)): only what stays in our own window
is done, whatever is said.

There is one profile on a PC. Signed out, only the sign-in opens, and it doesn't listen. A forgotten password is replaced after
Windows has confirmed the user with a PIN, face or fingerprint.

### Models

[ModelStore.cs](../Assistant.Engine/Features/ModelStore.cs) finds, gets, removes and moves the models, and
[Downloader.cs](../Assistant.Engine/Features/Downloader.cs) gets one: it goes on where it stopped, checks the size and SHA-256 of each file, and
only then puts all of them in place. What each version needs, and its files, is in
[FeatureList.cs](../Assistant.Engine/Features/FeatureList.cs). `check pc` in the voice console says what this PC can run.

There is no address to download from yet: `DownloadPlace.Ours` is the one place for it. A file is then at
`<address>/<version>/<file>`. Until then a missing model says so, with the button "Get from a folder": it copies the files of
`FeatureList` from a folder of yours, for example on a USB stick, with the same checks, and never changes that folder ([FolderSource.cs](../Assistant.Engine/Features/FolderSource.cs)). Models that somebody has added by hand are used, and
never removed or moved.

### A copy that runs without this repository

```powershell
dotnet publish src/Assistant.App -c Release -r win-x64 --self-contained -o C:\somewhere\VoiceControl
```

It needs neither .NET nor this folder. The file `installed.txt` next to it says that it is an installed copy. Such a copy has folders of its own,
named after its ID in [AppInfo.cs](AppInfo.cs), and never uses those of a copy from the repository
([AppFolders.cs](../Assistant.Engine/Features/AppFolders.cs)):

| Folder in `%LOCALAPPDATA%` | What is in it |
|---|---|
| `VoiceControlTest` | The program. Only the installer writes here |
| `VoiceControlTestData\user` | Your files, as below |
| `VoiceControlTestData\models` | Models |
| `VoiceControlTestData\logs`, `cache` | Logs without any words, and what OpenVINO makes of the models |

### Setup.exe

```powershell
powershell -ExecutionPolicy Bypass -File scripts\make-setup.ps1
```

It builds `Setup.exe` and an update package into `logs\setup\releases` with [Velopack](https://docs.velopack.io) (the tool `vpk` is in `.config/dotnet-tools.json`), and
installs nothing. Setup.exe installs for one user, without an administrator, with a shortcut in the Start menu. The camera's small models and Microsoft's C++ runtime are
in it; the speech model and longer requests are not. The version is in [Assistant.App.csproj](Assistant.App.csproj), or after `-Version`; `-Channel beta` is for people
who try new versions early. It is not signed yet: `-SignTemplate` in the script is the place for that.

`scripts\make-test-kit.ps1` puts Setup.exe, the speech model and a short text into `logs\test-kit`, for a USB stick.

Velopack starts the program with options of its own when it installs, updates or removes it. [Startup.cs](Startup.cs) answers them first of all, and only in an installed copy.

### New versions of the app

The windows know them only as [IUpdates](Engine/IUpdates.cs); [RealUpdates](Engine/RealUpdates.cs) does it, with Velopack behind [UpdatePackages.cs](Engine/UpdatePackages.cs).
There is no address yet: `UpdatePlace.Ours` is the one place for it. Until then the page Updates says "Coming later" and nothing is ever asked. To try it, an installed
copy can take new versions from a folder on this PC, and from nowhere else: `--updates-from logs\setup\releases`.

It looks at the start and as often as the page says, gets a new version quietly, and installs it at the next start; "Restart now" does it at once. It never restarts by
itself: after three days it asks once. What a version has to say is in [WhatsNew.md](WhatsNew.md). The package of the version before is kept: when a new version has not
come up twice, the third start puts the old one back and says so. That needs the new version to get as far as [Startup.cs](Startup.cs): one that ends before that can't do it.
What is remembered for that is in `updates.json`, next to your settings.

### Removing it

"Remove" on the page Updates, and Windows Settings, both let the installer do it. It starts the app once more with an option of its own, and there
[RealRemoval](Engine/IRemoval.cs) ends the app that runs, with its engine, microphone, camera and model server, takes its line out of Windows' start list, and deletes what the app
has kept. "Keep my words and settings for next time" leaves the folder `user`. Models that you have added yourself always stay, also in a folder of your choice.

What deletes is [Removal.cs](../Assistant.Engine/Features/Removal.cs): a fixed list of folders in `VoiceControlTestData`, no other path, and never through a link. Nothing of this works
in a copy that is not installed in its own place. Velopack leaves its log behind, `%LOCALAPPDATA%\velopack\velopack_VoiceControlTest.log`; there are no words in it.

Only an installed copy can start with Windows. It still never runs together with a copy from the repository or with the voice console: all of them want
the talk key.

## Your files

They are all in `%LOCALAPPDATA%\VoiceAccess` (an installed copy: see above), on this PC only, and never in git. The console uses those marked with *, too.

| File | What is in it |
|---|---|
| `settings.json` | What you set on the pages. Nothing that was said |
| `settings.v1.json` | Your settings as an older version of the app had left them. A newer one makes this copy before it changes them |
| `updates.json` | Which version ran last, which one waits, and when it was looked. Only in an installed copy |
| `setup.json` | How far you got in set-up, and what you wanted to have |
| `profile.json` | Your name and profile ID, and what 600,000 rounds of a slow hash make of your password. Never the password. It keeps your words apart from other people's: anyone who can use your Windows account can still open these files |
| `vocabulary.json` * | Your words, what they sound like, and whether they were learned |
| `correction-pairs.json` * | What you have corrected so far: two short pieces of text each, never a sentence |
| `personal_phrases.tsv` * | Other ways to say a command, which you said yes to |
| `app-names.json` * | Your short names for apps |
| `models.json` | Where the models are, when you have moved them |
| `errors.txt` | The last 40 errors for "Save a report": what kind, and where in the program. No words and no names |
| `activity.jsonl` | What you said and what was done, with the text of dictations. Only while "Keep this list" is on |
| `vision-profile.dat` * | How your head moves, for "Face and hands". Only numbers, encrypted |
| `quietened.json` * | Only while other apps are made quieter for you: how loud they were |

A file that can't be read is kept (`settings.broken.json`, and `.bad` behind the name of the others), and the page says so.

The list on Activity is in memory, for the last 200 things you said. It never has what is said while a password box has the
keyboard or while it is paused. The log in `logs/` has no words at all.

When something in voice control breaks, Home and the icon say so, and "Try again" on Home starts it again. An error in a window is
only a message: voice goes on. After the PC was asleep, the microphone, the talk key, the model server and the camera (when it
is on) are each used once, and voice control starts again when one of them doesn't answer. For the talk key that is one tap of
it, which no other program gets.

What the engine prints holds spoken words. The app keeps the last 500 lines in memory and never writes them to a file.

What was dictated is on the panel only while it is switched on, and in no file.

In the app, what is not connected yet is turned off and says "Coming later": answering Windows' own questions (Permissions), updates,
and downloads, until there is a place to download from. With `--pretend` all of it can be tried.

## Look at one screen

A screen has the name of its file in `design/ui-v8`:

```powershell
dotnet run --project src/Assistant.App -- --screen settings/04-general
dotnet run --project src/Assistant.App -- --screen set-up/01-welcome
```

## In a Debug build

| Keys | What opens |
|---|---|
| Ctrl+Shift+L | The engine's last lines, for finding problems. They hold spoken words |
| Ctrl+Shift+D | A list of everything that can go wrong in set-up |

A Release build has neither.

## Make pictures of all screens

```powershell
dotnet run --project src/Assistant.App -- --screens logs/pictures
dotnet run --project src/Assistant.App -- --screens logs/pictures-150 --scale 150
dotnet run --project src/Assistant.App -- --screens logs/pictures --only dictation/,updates/
```

This draws every screen in light and dark. Next to each picture is a second one, ending in `.compare.png`, with the design
on the left and ours on the right.

## Change a colour

Every colour has a name, such as `Brush.Primary.Base`, and is in three files:

- [Colors.Light.xaml](../Assistant.Theme/Colors.Light.xaml)
- [Colors.Dark.xaml](../Assistant.Theme/Colors.Dark.xaml)
- [Colors.HighContrast.xaml](../Assistant.Theme/Colors.HighContrast.xaml), where it is always one of Windows' own colours

Change it there and nowhere else: the pages only use the names. A new name must be in all three files, or a test fails.
Text sizes are in [Type.xaml](../Assistant.Theme/Type.xaml), and corners, widths and gaps in
[Shape.xaml](../Assistant.Theme/Shape.xaml). Make the pictures again to see what changed.

## Where things are

| What | Where |
|---|---|
| What the windows know about voice control ([IVoice.cs](Engine/IVoice.cs)), your words ([IYourWords.cs](Engine/IYourWords.cs)) and what was done ([IActivity.cs](Engine/IActivity.cs)), and the one place that uses the engine | [Engine](Engine) |
| The whole app: its window, its icon, hiding and quitting | [LiveApp.cs](LiveApp.cs), [Tray](Tray) |
| The status bar and everything that is shown over other apps; and what the engine tells it | [Assistant.Bar](../Assistant.Bar), [Assistant.Bar.Facts](../Assistant.Bar.Facts) |
| The settings: the file, and what they do | [Saved](Saved), [LiveSettings.cs](LiveSettings.cs) |
| What is turned off, hidden or said in other words in the real app | [Later.cs](Later.cs) |
| Everything that is made up: for --pretend, the pictures and the tests, and for the pages that are not connected yet | [Pretend](Pretend) |
| What the pages show and do | [ViewModels](ViewModels) |
| The pages of the main window | [Pages](Pages) |
| The windows that open on top | [Dialogs](Dialogs) |
| Set-up, and what can go wrong in it. The files are named like the design's | [SetUp](SetUp), [SetUpProblems](SetUpProblems) |
| The app's name, which is not decided yet | [AppInfo.cs](AppInfo.cs) |
| Buttons, switches, cards and all other controls | [Assistant.Theme/Controls](../Assistant.Theme/Controls) |
| The tests. They compare every screen with the design | [Assistant.App.Tests](../../tests/Assistant.App.Tests) |
