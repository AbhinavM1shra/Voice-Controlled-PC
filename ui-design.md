# UI design

Started 22 Dec 2026. First-draft canvas: https://claude.ai/artifact/PZebR8HftaFWkb6TkGPfUU (private until shared).
The full design is the Figma plugin below.

## Design system

The manager allows either Lenovo system. Using the **Lenovo Digital Design System** ("Cake&"), because it is made
for Windows software (Vantage and AI assistant kits, light and dark themes). The other, Lenovo Design System, is for
brand and marketing work.

**Decided 23 Dec 2026:** no red Lenovo artwork in the product (logo, tagline, red and purple gradient, letter shapes).
The design follows the digital system's own Windows app kit (`ui_kits/vantage`), chosen by Krish. A "Hello PC" theme was
also asked for, but no published theme with that name was found. To confirm with whoever gave the instruction.

**Decided 23 Dec 2026:** set-up has no picture or side panel, neither Windows nor Lenovo. Each step is one simple page
with everything in the middle (v8).

Taken from the kit:

- **Windows:** 1280 x 800, a 32 px title bar with the app mark, a 248 px menu with icons in three groups, a 48 px bar with
  search. Small windows only have a close button.
- **Cards:** corners 24, light shadow, no outline, title inside, two columns.
- **Set-up:** a 960 x 760 window with the kit's numbered step bar on top, a centred heading, and one thing to do: words
  to say in a tinted box, a key to press, or a gesture to copy. Back is bottom left; Skip and Next are bottom right.
- **Home:** a plain blue banner (`gradient/ui/cobalt`), no picture.
- **Controls:** tabs with a line under the open one, filled choice buttons, switches, tick boxes, messages and menus.
- **App mark:** a rounded tile with a microphone, in the main colour. It stands in until the app has a name and an icon.

Kept different on purpose: yes and no buttons in the question card are full width, because they are easier to hit when
pointing with the head.

Do not use the kit's `panel-art.png`: it is the red Lenovo logo. The design still shows a Windows-style wallpaper behind
the status bar in the everyday screens. It stands for the user's own desktop and is not part of the app.

To confirm with the manager: its notes call it a "Community" file, not an official brand spec; and the brand font,
Rookery New, is missing (Figtree stands in).

## Full design as a Figma plugin (23 Dec 2026, v8, not yet reviewed)

Two files, sent in chat:

- `voice-pc-figma-plugin-v8.zip` draws the whole design as editable layers on a new page. Tested in a stand-in for
  Figma, not in Figma itself.
- `voice-control-clickable-preview-v8.html` is the same design as a clickable page, opened in a browser. Results are
  pretend: nothing listens or is saved.

**30 Dec 2026: packed for another developer** as `voice-pc-figma-handover-v8.zip` (34 MB, sent to Krish in chat): plugin, clickable preview, pictures and sizes of all 122 screens,
13 ideas and 15 components, the plugin's source, and the colours as JSON. v8 is still the latest version. The design still says "Voice control", not "Cue". The Windows wallpaper in it is Microsoft's: don't ship it.

v8 has the same screens as v5. Only the look and layout changed.

122 screens plus 13 "Ideas for later", each in light and dark:

- Onboarding (26), Set-up problems (10), Next time it just starts (7), Commands (16), Dictation (7), Face and hands
  (19), Permission messages (8), Updates, space and removing (12), Home and settings (17).
- Ideas for later (13): kept apart because the app has no code for them.
- 15 components.

## Added in v5 (asked for on 23 Dec; none of it is built)

- **Set-up order:** welcome, sign in or create a profile, PC check, choose features, install, privacy choices, your
  words, your apps, permissions, Windows permission messages, tests, practice. The user carries on while the large
  model downloads.
- **Sign in:** one ID and password, kept on this PC. "Sync with other devices" is shown as coming later. The design
  shows a made-up profile, `priya`.
- **No questions the second time:** "Always allow these" and "Start with Windows" are ticked in set-up. At each start
  the app checks everything quietly and asks only about what changed, such as a missing headset.
- **Tests:** microphone and sound, camera, talk key, typing.
- **Permission messages:** the user answers with "allow" and a number that changes each time, by raising the eyebrows
  for 3 seconds, or by holding Right Shift for 3 seconds. No answer in 30 seconds means no. An unknown app needs
  "I trust this" as well. Passwords are never filled in. What Windows requires: `install-and-updates.md`.
- **Settings, 10 pages plus the profile:** Home, Activity, Features, General, Dictation, Your words, Face and hands,
  Permissions, Privacy, Updates.
- **Your words:** words, app nicknames, fixes and phrases. Plan for storing and using them: `user-dictionary.md`.
- **Activity:** kept only if the user agrees; copy, undo where possible, save to a file, delete.
- **Privacy:** the tick box for training our models saves the choice and does nothing else. It is off to start with.
- **Updates:** check now, update automatically, how often to check, free up space, send a report, remove.

Lenovo branding: none in the product since v6 (earlier versions had it). Red is still used for meaning: errors, such as
a wrong password, and words it is very unsure about.

## What the code settled

| Question | Answer in the code |
| --- | --- |
| Talk key | Right Shift; double tap for hands-free (`Program.cs`) |
| Bar position | Top centre (`IslandWindow.cs`) |
| Language | English only (Parakeet v2, `ModelCatalog.cs`) |
| Time to answer a question | 10 seconds (`BarFeed.cs`) |

## Changed in v4 because the code does something else

- Raising an open hand no longer stops anything. Four fingers held up opens Task View (`VisionLane.Hands.cs`).
- Pinch is off by default (hands at the keyboard read as pinches).
- Thumbs up and down also change the volume when no question is open.
- Safe plans run without asking. It asks when a step is risky or unsure, and one yes covers the whole plan.
- Esc does not cancel or stop anything, so the Esc hint is gone. Stop is by voice or the bar's button.
- Spelling mode is shelved, so "Spell it" is gone from the fix-a-word card.

## Added in v4 (in the code, missing from the design)

- Hand gestures: scroll, tabs, apps, Task View, desktop, back and forward, copy, paste, mute, zoom, volume; double blink.
- Bar buttons on hover (help, history, close), the history panel, sleep, hands-free, step progress.
- "Did you mean", "Do that, or type it?", dictation held because it was unsure, the app's own save question.
- Problem states: muted, no sound, no microphone, administrator window, wrong window, language model not answering.
- Volume, brightness, mute and dark mode by voice; lists by voice; "drag this here".
- Settings for sounds and ignoring other voices; phrases it learned; a first-run download screen.
- About, with credits. Parakeet's CC BY 4.0 licence requires attribution. Have the licence list checked before release.

## Cut or moved in v4

- Settings menu went from 11 pages to 6. v5 has 10, because of the new Activity, Features, Permissions, Privacy and
  Updates pages.
- Only 6 of 18 gestures are on in the design: smile, eyebrows, thumbs up, thumbs down, one finger, three fingers. The
  code turns nearly all of them on; this is a proposal.
- Moved to later: recent apps and files, tone per app, saved text, taught commands, start my day, carry on where you
  left off, read back, quiet during calls, presenting, pause when looking away. Activity with undo came back in v5.

## In the main design but not built

- Any settings window, onboarding or tray icon. Options are command-line flags or YAML today.
- Outlining the target while asking. Moving the question from the bar to a card.
- The fix-a-word card with suggestions, marks drawn on the text, "fix after 3 times". The feedback panel can delete
  a word or mark it right or wrong.
- Turning single gestures on and off from a screen.
- The first-run download (models come from scripts).
- Everything under "Added in v5".

## Open decisions

- Bring back a hand gesture for stop? Suggested: open hand stops while something is running, Task View otherwise.
- Agree the six starting gestures.
- The app's name (onboarding and settings say "Voice control").
- ~~Agree the bar's look with Abhinav~~ **Decided 24 Dec (Krish): the UI comes only from our side**, so the bar follows this design (the
  Cake& colours in light and dark, one fixed width) and not his near-black capsule that grows. Krish saw pictures of it on 24 Dec and likes it.

## Build notes (proposed)

- The system's components are React. For our .NET app, copy colours, type, spacing and corners into a WPF theme.
- The bar, card and overlays must never take focus, or dictation breaks.
- The bar shows no live words while listening, because live captions are off until the model licence is settled.
- "Your voice stays on this PC" (onboarding): check this stays true for every feature before release.
