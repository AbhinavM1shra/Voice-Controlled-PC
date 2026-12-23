# Brief for Claude Code: new UI, stage 4 (General, Dictation, Your words and Activity work for real)

Written 23 Dec 2026, from the code on `ui-stage-3` at "App step 8: the READMEs". Stage 3 made one real app. Krish has not
tested it by voice yet, so a mistake from stage 3 can still turn up here. If you find one, fix it in a commit of its own.

## Goal

Four pages stop saying "Coming later": General, Dictation, Your words and Activity. What the user sets there works, is
remembered, and shows what is really in the user's files. The other pages stay as they are.

## Rules

1. Do not edit the `VoicePc.*` projects or `external/`. If you need something from them, write it in
   `docs/requests-for-voicepc.md` and work around it. `Assistant.Speech.VoicePc` is ours and may change.
2. The console behaves exactly as today. Check it with `tools/console-check` at the end.
3. **Whenever you run the app or the console yourself, use `--no-act`.** Do not turn on the camera.
4. **Never touch Krish's own files** in `%LOCALAPPDATA%\VoiceAccess`. Step 1 adds `--user-folder` for that. Use it, with an
   empty folder under `logs/ui-stage-4/`, every time you run the app. Tests use temporary folders.
5. **Spoken words** may be written only to the files named in this brief, in the user's folder. Never to a log or to git.
6. The UI thread never waits for the engine, and the engine never waits for the UI thread. Files are read and written away
   from both.
7. Show nothing as real that is not. A row without code behind it says "Coming later". A row that this brief hides is
   hidden only in the real app: `--pretend`, `--screen` and `--screens` look as they do today.
8. No new NuGet packages. No pushing. Leave `demo/output` and `tools/slm-dataset` alone, and add files by name.
9. After each step: build, all tests green, commit on the branch `ui-stage-4`, and a five-line report.

## Step 1: groundwork

- **One set of user files.** Today the engine makes its own `UserVocabulary`, `CorrectionPairs`, `PersonalPhrases` and
  `DictationHistory` at each start. If the pages made their own too, one would write over the other. So make one object with
  all of them, plus the new ones of steps 6 and 7. The app makes it once and gives it to each engine through `EngineHost`.
  Without it (the console) the engine makes its own, as today. "Type that again" then also works after a restart.
- They tell when they change, from any thread, so an open page follows what is learned by voice.
- `--user-folder <folder>`: settings and all these files are there and not in the user's own folder.
- The windows and view models use them through a small interface next to `IVoice`, with a pretend version. `RealVoice` or a
  neighbour in `Engine/` stays the only place that knows the engine's types.
- `VoiceSettings` gets the new settings of steps 2 and 3. Those that are only read at the start restart the engine with the
  rules of stage 3: quietly, once for two quick changes, never during an action, a dictation or a question, and back to the
  old value with the reason if it doesn't start.
- **Starting has become slower:** the restart check of `tools/console-check` gave 7.2 to 8.9 seconds on 23 Dec, and 4.7 to
  7.5 after stage 2. Run it for `ui-stage-2` and `ui-stage-3` one after the other on a quiet PC. If something we added costs
  time, fix it; otherwise say that it was the PC.

## Step 2: General

| Row | What it does |
|---|---|
| Microphone | A list: "Windows' default" and every microphone that is on now, with Windows' names. Restarts the engine. `WasapiCaptureOptions.DeviceId` exists; pass it through `VoiceOptions` and `VoicePcOptions` |
| Test | Listens to the level for up to 5 seconds and says it in the row: "It hears you", "Very quiet. Move closer or turn it up in Windows", or "No sound". Uses the running engine's `InputLevel`. Records nothing, and does nothing that is said meanwhile |
| Talk key | "Change" opens a small window in our design with these choices: Right Shift, Right Ctrl, Right Alt, Caps Lock, Pause, F8, F9, F10. It says: "While Voice control is on, this key only talks." Restarts the engine |
| Sounds | `FeedbackBarOptions.Earcons`. It is only read when a bar opens, so `BarKeeper` opens a new one with the state of that moment. No restart |
| Bar position | Stays "Coming later". Add a wish to `docs/requests-for-voicepc.md`: the bar at the bottom of the screen |
| Start with Windows | Stays "Coming later", because it needs the installed app. Do not write anything to Windows' start-up list |

- Save the microphone's id and name. If it isn't there at the start, or is unplugged, use Windows' default and say so in the
  row: "“Headset” isn't connected, so it uses Windows' default". When it comes back, use it again.
- The list follows what is plugged in, without opening the page again.
- Leave out Right Alt when the keyboard layout uses it to type characters (AltGr).
- Everything that names the talk key shows the new one: Home, the bar, the icon and "What can I say".

## Step 3: Dictation

| Row | What it does |
|---|---|
| Email, documents and web | "Tidy" is as today. "Word for word" makes everything that is `clean` today `verbatim`: `dictation_style` and the `modes` in `formatting.yaml` |
| Code editors and terminals | "Word for word" is as today. "Tidy" makes them `clean` |
| Large numbers | `numbers.grouping`: 1,000,000 is western and 10,00,000 is indian |
| Learn names you correct | `dictation.learn_corrections`. Small text: "After you correct it the same way twice" |
| Fix repeated mistakes for you | Hidden. In the code it is the same thing as the row above |
| Mark words it's unsure about, Show the dictation panel | Stay "Coming later". Today they need `--feedback`, which writes words to files |

- Change the loaded settings in one place, like `LoadSettings` does for `NearMatch`. Never write to `data/`.
- Terminals keep `full_stop: false` and `capital: false` in both choices.

## Step 4: Your words, the tab Words

- **Add, edit and remove** work on `UserVocabulary` and count at once, also for the recogniser's hints. "How it sounds" may
  hold several, with commas. `Edit` changes a word in one step, and keeps whether it was learned.
- "What it is" (name, place…) is hidden, because nothing uses it. The small text says "Sounds like …" or "Learned from your
  corrections". The card with "Say it to test" is hidden.
- **Stop bad entries, and say why under the box:** a "how it sounds" that is only everyday words (`CorrectionPairs` has a
  list) would change them everywhere, because these fixes don't look at how sure the model was. The same for something shorter
  than 3 letters, and for the limits in `UserVocabulary`.
- **Hints for the recogniser:** too many make it hear them everywhere. Find out how many it takes and which ones win. Send at
  most 50 of the user's words, the last added first. The rest still work as fixes. Show the numbers in your report.
- **Suggested:** what the user has corrected once (`CorrectionPairs`): "You corrected this once". Add makes it a word with that
  sound. Ignore forgets the pair.
- **Bring in a list:** a text or CSV file with one word on each line, or a `.hexwords` file. A line can also be
  `Raunak = rownak, ronak`. First show what will be added and what is left out and why, and then ask. The small text says
  "A text or CSV file, one word on each line". Excel files are not read.
- **Save a copy:** a file the user chooses, CSV or `.hexwords`.
- If `vocabulary.json` can't be read, the page says so.

## Step 5: Fixes and My phrases

- **Changes these for you:** words that were learned, one row for each sound: "rownak becomes Raunak". ✕ removes that sound,
  and the word too when it was learned and has no other sound. The on and off switch is hidden.
- **Still learning:** the same pairs as Suggested. "Always do this" learns it now, and ✕ forgets it.
- **Never changes:** hide this card. It says that real words are only changed when it's sure, and the code doesn't check that.
- **My phrases:** what is in `personal_phrases.tsv`, with what each does in plain words and not the command's id. ✕ removes it
  from the file and from the running engine: `TolerantMatcher` can learn but not forget, so add that.

## Step 6: Apps

- The user's short names are in `app-names.json` in the user's folder, and join `app_aliases` when the settings load.
  "Open" and "switch to" work with them.
- "Add an app" and "Edit" open a small window: choose an installed app from a list with a search (the names in `AppIndex`) and
  type the short name. It works before the engine has started, too.
- Refuse, and say why: a name that is already a command, or that already opens another app.
- If the app is no longer installed, the row says so.
- The tile shows the app's first letter in a colour from the theme.

## Step 7: Activity

The log holds no words, on purpose. So this is a new list, kept apart from it.

- **One line for each thing that was said:** the time, what was done ("Opened Word", "Typed 17 words in Notepad", "Did
  nothing"), what was heard, and for dictation the text. `VoiceLog.Entry` is made at the right moment and `BarFeed` has the
  words for the results. Several steps of one request are one line.
- **Never in the list:** anything while a password box has the focus, what was heard while it was paused, and voices it ignored.
- In memory it holds the last 200 of this run.
- **Keep this list is off at first.** Small text: "Only on this PC. When this is off, the list is gone when you quit." When it
  is on, the list is in `activity.jsonl` in the user's folder. Turning it off asks, and then deletes the file.
- **Delete after** 7, 30 or 90 days: old lines go at the start and once a day. It can only be changed while the list is kept.
- **Delete all** asks first. It empties the list, the file, and what "type that again" remembers.
- **Save to a file:** CSV that Excel opens well, also with ₹ and Hindi. A text that begins with `=`, `+`, `-` or `@` must not
  run as a formula.
- The page groups by day: "Today", "Yesterday", then dates. Search and the filter work on all of it. New lines appear while
  the page is open, without moving what the user is reading.
- "Copy" copies a dictation. Undo, Close it, Teach it and "Can't be undone" are hidden for now.
- `dictation.history_on_disk` stays off, and "type that again" works as today.

## Step 8: tests and report

- Tests with stand-ins: each new setting saved, loaded, and applied or gone back; the microphone that is missing and comes
  back; words added, changed and removed while the engine runs and while it restarts; a broken file of each kind; a refused
  sound and a refused short name; both lists of corrections; forgetting a phrase; Activity on, off, too old, deleted, and
  with a password box.
- Every new button, list and window has a name for screen readers, works by keyboard, and can be read and clicked by voice
  ("click change", "click right control", "click save").
- Pictures of the four pages from the real app, light and dark, with a few entries in a test folder. Compare them with the
  design; what is hidden may differ.
- The same recordings as in stage 3, with `tools/console-check`.
- README: the new option, the new files and what is in them.
- Final report: tests before and after, start time, memory, the numbers of step 4, and what you could not check.

## What Krish tests by hand (about 20 minutes)

The first 9 are from stage 3 and still open.

1. Hold Right Shift: "open notepad". Then dictate: "The total is one thousand five hundred rupees."
2. "Show numbers", then say one of them.
3. Close the bar with its ✕. In Notepad say "close this window": the bar comes back with the question. Answer "no".
4. "Open settings and go to Bluetooth."
5. In our window: "click General", then "click hands-free", twice.
6. Pause from the icon near the clock, say a command (nothing happens), then "wake up".
7. Turn on Face and hands, try a smile and a hand gesture, and turn it off: the camera light goes out.
8. Close the lid for a minute, open it, and say a command.
9. Appearance on Dark, quit from the icon, open it again: still dark.
10. Choose another microphone, press Test, then say a command.
11. Change the talk key to Right Ctrl and say a command with it. Then change it back.
12. Turn Sounds off: no sound when it starts listening.
13. Add a name it always gets wrong, with how it sounds, and dictate it.
14. Give Outlook the short name "mail" and say "open mail".
15. Dictate something, look at Activity, press Copy, and paste it. Quit and open again: the list is empty, because it isn't kept.

## Out of scope now

Face and hands page, Permissions, Privacy, Updates and the other Features rows (next stage); set-up; the bar's new look and
place; start with Windows, the installer and updates; marking unsure words without `--feedback`.
