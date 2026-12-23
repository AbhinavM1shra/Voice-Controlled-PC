# Brief for Claude Code: new UI, stage 1 (the look, with pretend data)

Written 23 Dec 2026. The whole plan is `ui-build-plan.md` in the Claude project. This brief covers stage 1 only.

## Goal

A normal Windows app, `Assistant.App`, that opens the new main window and the set-up window from the v8 design. You can
click through every screen in light, dark and high contrast. Everything it shows is pretend. The microphone, camera,
models and commands are not connected, so the working app can't break.

Decided by Krish on 23 Dec 2026: WPF, the same technology as the status bar.

## What is already here

| Where | What |
|---|---|
| `src/Assistant.Theme/` | Colours (light, dark, high contrast), text sizes, corners, shadows, 70 icons, fonts. Made from the design's own values |
| `design/ui-v8/set-up/` | The 26 set-up screens, in order |
| `design/ui-v8/set-up-problems/` | 10 screens for when set-up goes wrong |
| `design/ui-v8/settings/` | Home, the settings pages, the profile and the small windows (17) |
| `design/ui-v8/controls/` | Buttons, switches, tick boxes and the other parts, each drawn in light (left) and dark (right) |

Each screen has three files: `.light.png` and `.dark.png` (what it must look like, at 100%) and `.layout.txt` (exact
sizes, colours, words and links). Always open the picture and the layout file before building a screen.

How to read a layout file:

```
Button / Install [864.9,704 71.1x40]  row, pad 0 16 0 16, fill Primary.Base, corner 20, control: Button (Type=Primary, Size=Medium), CLICK opens set-up/07-installing
"What do you want?" [200,144.2 560x38.4]  Text.Greeting, Text.Primary, center
```

- `[left,top width x height]` from the top left of the window. `pad` is top, right, bottom, left.
- For words, the first name is the text style (`Text.Greeting`). The second is the colour. Every colour name is a brush
  key with `Brush.` in front: `Text.Primary` is `Brush.Text.Primary`.
- `Theme=Light` and "same as in …" are notes, not words to show.
- Copy the words exactly, including the curly quotes. Do not reword them.

## Rules

1. **New files only.** Two projects, `Assistant.Theme` and `Assistant.App`, plus `tests/Assistant.App.Tests`. The only
   existing file you change is the solution file. Do not touch `Program.cs`, the `VoicePc.*` projects or `external/`:
   those are Abhinav's or belong to later stages.
2. **`Assistant.App` references only `Assistant.Theme`.** No engine, no microphone, no camera, no network, no saving. It
   writes no files, except pictures when asked with `--screens`.
3. **All pretend data in one folder**, `Assistant.App/Pretend/`, behind view models. Later the engine replaces that folder
   and the pages stay as they are. No made-up values inside page files.
4. **Never keep what is typed in a password box.** Not in a field, a log or a test. Any password is accepted.
5. **No fixed colours, sizes or fonts in pages.** Use the theme's keys. The only exceptions are the six coloured app tiles
   (Outlook, Word and so on), whose colours are in the layout files.
6. **The app's name is not decided.** Put "Voice control" in one place (`AppInfo.Name`) and use it everywhere.
7. **No pictures of any kind**, no Lenovo logo and no red Lenovo artwork. Red is only for errors.
8. **Every control works by keyboard and has a name** for screen readers and for our own voice commands ("click Next").
   Step 7 has the details, but build it in from the start.
9. No new NuGet packages. If you think one is needed, stop and ask.
10. After each step: build, `dotnet test` green, look at your own pictures next to the design, commit on the branch
    `ui-stage-1`, and write a five-line report (what was built, tests added, what differs from the design, anything
    surprising). Then go on. Stop and ask only if a step can't work at all.

## Step 1: make the theme build

- Add both projects to the solution. Follow the other projects' style (comments, naming, .NET 10).
- **The theme files have never been compiled.** They were made on a computer without WPF. Their values, key names and
  icon shapes were checked against the design, but not loaded. Fix whatever doesn't load. Keep every key name and value.
- Check that text really uses Figtree and does not quietly fall back to Segoe UI: read `GlyphTypeface.FamilyNames` for
  regular, medium and bold in a test.
- `ThemeManager`: Windows, Light or Dark. "Windows" follows the user's setting and changes while the app is open. High
  contrast always wins. It swaps only the `Colors.*.xaml` file, so pages use `DynamicResource` for brushes.
- The app manifest sets per-monitor DPI (PerMonitorV2).
- A test that the three `Colors` files hold the same keys.

## Step 2: controls, and a way to see them

Build these as styles or small controls in `Assistant.Theme`, so the status bar can use them later:

- Button: primary and secondary, medium (40 high) and small (32 high). Icon-only button (32 round).
- Switch, tick box, round choice (set-up cards), choice buttons ("Top / Bottom"), tabs, drop-down, text box with hint,
  password box with show and hide, slider, progress bar.
- Card, settings row (title, small text, control on the right, line under all but the last), chip, chip with ✕, message
  box (info and error), menu item, step bar, key picture, number label.
- Icon: a `Path` in a 24 x 24 `Canvas` in a `Viewbox`, filled with the text colour next to it.

Base them on the standard WPF controls (`Button`, `CheckBox`, `RadioButton`, `TabControl`, `ComboBox`, `Slider`), so
keyboard and screen reader support comes with them. A switch is a `CheckBox` with a new look.

The design does not draw these states. Use these starting values, in the theme:

| State | Look |
|---|---|
| Pointer over | 8% of the text colour laid over the control |
| Pressed | 12% of the text colour laid over it |
| Turned off | 40% opacity |
| Keyboard focus | a 2 px `Brush.Primary.Base` ring, 2 px outside the control, only when the keyboard is used |

Add two start options, for you and for Krish:

- `Assistant.App.exe --screen settings/04-general` opens one screen by its file name in `design/ui-v8`.
- `Assistant.App.exe --screens <folder>` draws every screen in light and dark to PNG at 100%, and next to each one a
  picture with the design on the left and ours on the right. Add `--scale 150` for 150%.

Use `--screens` after every step and look at the pictures yourself. Fix what you see before you commit.

## Step 3: the main window

- 1280 x 800 to start, at least 960 x 640, and it can be resized. Our own 32 px title bar with `WindowChrome`. Dragging,
  double-click to maximise, and Windows snapping still work, and a maximised window doesn't run off the screen edge.
  Windows draws the outer corners and shadow, so ignore those two in the layout files.
- The menu (248 px) with its groups, and the profile at the bottom. "Hide menu" shrinks it to icons with tips.
- The top bar: search, "Help with commands" and "Pause".
- Search finds settings by their title and small text, and opens the page with that row in view. Ctrl+F goes to it.
- The page area scrolls when needed. Under about 1000 px wide, the two columns become one.

## Step 4: settings pages

In this order: Home, General, Dictation, Face and hands, Features, Permissions, Privacy, Updates, Activity, Your words
(its four tabs), Your profile. Then the windows that open on top: Edit a word, Change gestures, About.

- Switches, choices and drop-downs can be changed and stay changed until the app closes.
- Lists work with pretend data: add and remove a word, remove a phrase, filter and search Activity.
- "Appearance" on General really changes the theme.
- **Buttons with nothing behind them yet** show a small tip: "Not working yet". That covers every link marked "a later
  stage" and every button without a link in the layout file, unless this brief says what it does (the window buttons,
  search, "Hide menu", and the list buttons above).

## Step 5: set-up

- One window, 960 x 760, opened with `--screen set-up/01-welcome` and from "Practise again" on Home. The step bar stays
  still and only the page changes.
- Back, Next, Skip and the other links go where the layout files say. Two screens move on by themselves (04 and 18).
- Set-up has no picture and no side panel. Everything stays in the middle, as drawn.
- "Test your microphone" and "Test your camera" show their finished state. Do not open either device.
- The status bar in the practice screens is only drawn inside the page. Do not use the real one.

## Step 6: set-up problems

- The 10 problem screens, reached with `--screen` and from a small list that opens with Ctrl+Shift+D. That list must not
  exist in a Release build.

## Step 7: keyboard, screen reader and voice

- Every control has a UI Automation name equal to the words the user sees on it. Icon-only buttons get a clear name
  ("Close", "Hide menu", "Remove Priya"). A switch's name is its row's title, and the small text is its help text.
- Page titles and card titles are headings (`AutomationProperties.HeadingLevel`).
- Tab order follows the reading order. When a page opens, focus goes to its first control. Enter presses the main button.
  Esc closes the windows that open on top and nothing else.
- In high contrast, selected items need a 2 px border, because the tints disappear there.
- Text stays readable and nothing is cut off at 100%, 150% and 200%.

## Step 8: tests and report

- `tests/Assistant.App.Tests`, with the same test framework as the other test projects:
  - every screen opens in light, dark and high contrast with no binding errors and no missing keys;
  - every control you can click has a name, and a button's name equals its words;
  - every link in the layout files opens the screen it names;
  - `Assistant.App` references only `Assistant.Theme`.
- A short `README.md` in `src/Assistant.App`: how to start it, `--screen`, `--screens`, and how to change a colour.
- Final report: the pictures folder, the list of differences from the design, memory use with the main window open, and
  how long it takes to open.

## How close it must be

Colours and words exact. Positions and sizes within 4 px. Known differences, not mistakes:

- **Letter spacing:** WPF has none, so lines are a little shorter than in the design.
- **Thin lines:** the design uses 0.5 px. Use 1 px with `SnapsToDevicePixels`, because 0.5 px can vanish at 100%.
- **Shadows:** two layers in the design, one in WPF. Put the shadow on an empty `Border` behind the card, never on the card
  itself, or its text turns blurry.
- **Small buttons:** the layout files say corner 20 on a 32 px button. Use `Corner.ButtonSmall` (16), which looks the same.

## Out of scope now

The engine and `Program.cs` (stage 2), the icon near the clock and saving settings (stage 3), connecting pages to real
settings (stage 4), real tests and permissions (stage 5), the real status bar and its cards (stage 6), PC check, downloads,
installer and updates (stage 7). The face and hands set-up screens and the update windows also come later.
