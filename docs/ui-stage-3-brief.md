# Brief for Claude Code: new UI, stage 3 (the app starts the engine)

Written 23 Dec 2026, from the code on `ui-stage-2` at e50f14c. Stage 1 made the windows with pretend data. Stage 2 made
`VoiceEngine`, which any program can start and stop.

## Goal

One real app. You open `Assistant.App`, the bar appears and voice works, without a console. It has an icon near the clock,
remembers a few settings, and can be used by voice itself. The console stays as it is, for testing.

## Rules

1. Do not edit the `VoicePc.*` projects or `external/`. If you need something from them, write it in
   `docs/requests-for-voicepc.md` and work around it.
2. The console behaves exactly as today, except for step 2 (not together with the app). Check it with
   `tools/console-check` at the end.
3. **Whenever you run the app or the console yourself, use `--no-act`.** Do not turn on the camera: Krish tests that.
4. **The engine's printed lines hold spoken words.** The app keeps the last 500 in memory and never writes them to a file.
5. **The UI thread never waits for the engine**, and the engine never waits for the UI thread. The engine reads our own
   windows through UI Automation, which needs a UI thread that answers. A wait on either side can freeze both.
6. Show nothing as real that is not. What is not connected says "Coming later" (step 5).
7. No new NuGet packages. No pushing. Leave `demo/output` and `tools/slm-dataset` alone, and add files by name.
8. After each step: build, all tests green, commit on the branch `ui-stage-3`, and a five-line report.

## Step 1: the engine inside the app

- `Assistant.App` references `Assistant.Engine` and gets its target framework. Regional settings stay on.
- The view models talk to a small interface with two versions: the real engine, and today's pretend data.
- **Pretend stays:** `--pretend` opens the app as in stage 1. `--screen` and `--screens` always use it, so the pictures don't
  change. The tests use it too: a test never starts the real engine, microphone or model server.
- New options: `--no-act` and `--no-slm-start`, as in the console.
- The window is there within a second and the engine starts behind it. Home says how it is going:

| Engine | Title of the banner | Text |
|---|---|---|
| Starting | Starting… | This takes a few seconds. |
| Ready | Everything's working | Hold Right Shift and say what you need. |
| Ready, no microphone | It can't hear you | the engine's own words |
| Paused | Paused | Say "wake up" or press Resume. |
| Failed | Voice control didn't start | the engine's own words, and a button "Try again" |

  The talk key's name comes from the engine.
- **The bar must look the same as in the console.** It runs on its own UI thread, but WPF also looks for styles in the app's
  resources, and our theme has styles for every `ToolTip` and `ScrollBar`. The bar uses both. If they reach the bar, put
  those styles in our windows' resources and not in the app's. Compare pictures of the bar, its tips and its history panel
  from both programs.
- `scripts/app.ps1` starts the app, like `run.ps1` does for the console.

## Step 2: one app, one copy

- Opening it a second time brings the first window to the front and ends.
- The app and the console can't run together, because both want the talk key and port 8000. The second one says so in plain
  words and ends. `--wav` and the other checks without a microphone are not affected.
- **Icon near the clock**, made from the app mark in the theme, in the sizes Windows needs. It shows three states: listening,
  paused, and something is wrong. Its tip says the same in words.
- Click opens the window. Its menu: Open, Pause or Resume, Show the bar or Hide the bar, Quit. It works by keyboard and has
  names for a screen reader. Windows' own functions or the WinForms icon are both fine.
- Closing the main window hides it. The first time, a Windows message says: "Voice control is still on. Open or quit it from
  its icon near the clock."
- Quit hides everything at once, stops the engine in the background and then ends. After 10 seconds it ends anyway. No model
  server, hook or process may be left.
- If the icon can't be made, or Explorer restarts, the app must not become unreachable: add the icon again, and opening the
  app again always shows the window.

## Step 3: the bar and Pause

- **Closing the bar only hides it.** The engine runs on and voice still works. "Show the bar" opens a new one, with the mode
  and state of that moment, not the ones from the start.
- `FeedbackBar` can't be reopened, so the engine makes a new one. Nothing may still be connected to the old one.
- **A question must be seen.** When Block 9 asks something while the bar is hidden, the bar comes back with the question and
  stays. The same for a warning that something was not done.
- Pause (top bar and icon) does the same as saying "go to sleep", and Resume the same as "wake up". The buttons follow when it
  is done by voice. The help button in the top bar shows what the bar's "What can I say" shows.

## Step 4: settings that are remembered

- `%LOCALAPPDATA%\VoiceAccess\settings.json`, next to the user's phrases and words. Plain text with a version number.
- Write to a new file and then replace the old one, so that a crash can't leave half a file. A file that can't be read is
  kept as `settings.broken.json`, the app starts with the defaults, and Home says so. Settings it doesn't know stay in it.
- Never in `data/`, and nothing that was said.

Connected in this stage:

| Setting | Where | How |
|---|---|---|
| Appearance | General | at once |
| Hands-free | General | at once; also follows the double tap of the talk key |
| Ignore other people's voices | General | restarts the engine |
| Longer requests | Features | at once; if it is off when the app starts, the model server is not started |
| Face and hands | Features | restarts the engine with the same gestures as `--gesture` |
| Bar shown or hidden | the icon's menu | at once |
| Window size and place | | on closing; never off the screen |

- **Restarting:** only when it is really needed, and once if two changes follow each other quickly. While it runs, the setting
  shows "Starting again…" and can't be changed. Never in the middle of an action, a dictation or a question: wait until it has
  ended.
- If the engine doesn't start with a new setting, go back to the old one and say why.

## Step 5: what is not connected yet

- In the real app, a page with nothing connected (Activity, Dictation, Your words, Face and hands, Permissions, Privacy,
  Updates) gets one message box at the top: "Coming later. This page shows examples and changes nothing yet." Everything on
  it is turned off.
- On Home, General and Features, only the rows from step 4 work. The others are turned off, with the help text "Coming later".
- No made-up person: no "Priya" and no profile at the bottom of the menu. The greeting is only "Good morning", "Good afternoon"
  or "Good evening".
- No made-up numbers on Home: hide the card with the download. "Practise again" and "Check again" are turned off.
- The version is the program's real one.

## Step 6: use our own windows by voice

People who can't use a mouse must be able to do everything here.

- With our main window in front, these work: "click General", "click Hands-free", "show numbers" and a number, "scroll down",
  "click search settings" and then "type sounds", "close this window" (it hides, after a yes), and "open voice control" when
  it is hidden.
- "Open voice control" needs help from the engine: the app is not in the Start menu yet, so the app index doesn't know it. The
  engine asks the host to show its window. In the console the sentence does what it does today.
- It must read our window as fast as other windows. If it is slower, find out why.
- The bar, the tip windows and the numbers overlay are never the target. Our main window is.
- With `--no-act` you can test the reading and which control each sentence would click. Krish tests the clicking.
- Dictating into our search box works in dictation mode. A password box is never filled in.

## Step 7: when something goes wrong

- An error in a window shows a message and does not stop the voice. An error in the engine shows on Home and in the icon,
  with "Try again".
- When Windows shuts down or the user signs out, stop quickly and leave nothing behind.
- After sleep: the microphone, the talk key, the model server and the camera must work again. Listen for Windows' message that
  the PC woke up, check them, and restart the engine if one doesn't answer. You can test the check itself; Krish tests the lid.
- In a Debug build, Ctrl+Shift+L opens a window with the engine's last lines, for finding problems. A Release build doesn't
  have it.

## Step 8: tests and report

- Tests with a stand-in engine: every state on Home and in the icon; settings saved, loaded, broken and from a newer version;
  one restart for two quick changes; no restart during a question; going back to the old setting; hide and show the bar; a
  question while the bar is hidden; a second copy; quitting while it starts.
- The test "the app uses only the theme" changes: windows and view models may use the interface from step 1, and only one
  place may use the engine.
- A check outside the tests: open and quit the real app 5 times with `--no-act`. Nothing may be left behind.
- `tools/console-check` against the recordings of stage 2.
- README: how to start the app, its options, where the settings are.
- Final report: tests before and after; time until the window shows and until it listens; memory with the window open, hidden,
  and compared with the console; what you could not check.

## What Krish tests by hand (about 15 minutes)

Some of these were left over from stage 2. Start with `powershell -ExecutionPolicy Bypass -File scripts\app.ps1`.

1. Hold Right Shift: "open notepad". Then dictate: "The total is one thousand five hundred rupees."
2. "Show numbers", then say one of them.
3. "Close this window", then answer "no".
4. A longer request: "Open settings and go to Bluetooth."
5. Tap Right Shift twice, say a command, tap twice again. The Hands-free switch in the app follows.
6. Bring our window to the front: "click General", then "click Hands-free".
7. Close the bar with its ✕: voice still works. Say "close this window" in Notepad: the bar comes back with the question.
8. Close our window, then open it again from the icon near the clock.
9. Pause from the icon, say a command (nothing happens), then "wake up".
10. Turn on Face and hands. Try the head pointer, a smile and one hand gesture. Turn it off: the camera light goes out.
11. Change Appearance to Dark, quit from the icon, and open it again: it is still dark.
12. Open the app twice. Then try to start the console while the app runs.
13. Close the lid for a minute, open it, and say a command.
14. Quit. In Task Manager, `Assistant.App` and `ovms` are gone.

## Out of scope now

The other settings, choosing a microphone, changing the talk key, starting with Windows, Activity and Your words (stage 4),
set-up (stage 5), the bar's new look (stage 6), and the installer, updates and folders of an installed app (stage 7).
