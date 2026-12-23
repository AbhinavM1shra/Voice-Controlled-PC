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
| `--play <file or folder>` | Only in a Debug build: it hears these .wav files instead of the microphone, one after the other, and stays open. Everything else is as always, so turn hands-free on, or hold the talk key. With `--play-round` it begins again after the last one |
| `--skip-set-up` | Set-up doesn't open by itself, also when it was never finished |
| `--pretend` | Only the main window, with pretend data: no engine, microphone or saving |

Closing the window only hides it. The app stays near the clock: click its icon to open the window, or right-click it and
choose Quit. Opening the app a second time shows the window of the first. The app and the voice console can't run
together, because both want the talk key and the model server's port: the second one says so and ends.

The status bar can be hidden: with its ✕, or from the icon's menu. Voice works without it. A question, or a warning that
something was not done, brings it back. Pause does the same as saying "go to sleep", and Resume the same as "wake up".

Our own windows can be used by voice like any other app's: "click General", "show numbers", "scroll down", "close this
window" (it hides, after a yes) and "open voice control".

### What the pages change

Everything goes through [LiveSettings.cs](LiveSettings.cs): it saves the setting, gives it to the engine, and says in the row when
something is the matter. Most settings count at once. The rest needs a new start of the engine, about 5 seconds, which waits
until nobody speaks: `VoiceSettings.StartedAs` in [IVoice.cs](Engine/IVoice.cs) says which. Face and hands only starts again for a
face or a hand that it didn't look for before; single gestures, the camera and steadiness count at once.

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

## Your files

They are all in `%LOCALAPPDATA%\VoiceAccess`, on this PC only, and never in git. The console uses those marked with *, too.

| File | What is in it |
|---|---|
| `settings.json` | What you set on the pages. Nothing that was said |
| `setup.json` | How far you got in set-up, and what you wanted to have |
| `profile.json` | Your name and profile ID, and what 600,000 rounds of a slow hash make of your password. Never the password. It keeps your words apart from other people's: anyone who can use your Windows account can still open these files |
| `vocabulary.json` * | Your words, what they sound like, and whether they were learned |
| `correction-pairs.json` * | What you have corrected so far: two short pieces of text each, never a sentence |
| `personal_phrases.tsv` * | Other ways to say a command, which you said yes to |
| `app-names.json` * | Your short names for apps |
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

In the app, what is not connected yet is turned off and says "Coming later". All pages work, except for downloads (Features),
answering Windows' own questions (Permissions) and updates. With `--pretend` all of it can be tried.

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
