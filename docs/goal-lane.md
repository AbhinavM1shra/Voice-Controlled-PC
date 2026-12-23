# The goal path (slm.goal_lane)

Words that name an outcome or a situation, not a step ("my yoga class starts in five minutes"), get a plan from a page of
their own. Everything here is read from the code as of 22 Dec 2026. The prompt texts below are copied from it by a script.

## How words are routed

1. Block 6b asks the command page (`ShortPlanner.System`) for a plan, with the remark check beside it (not asked when the words are an order, `ShortPlanner.IsOrder`).
2. If that plan has a step the words say, or answers them, it stands (`SlmEscalation.SaysTheStep`). Typing, `enter`, asking back, or writing the whole sentence back does not count. A plan with a delete nobody asked for counts as empty (`DeleteRules`).
   Exception: a plan that opens or presses something the words do not name (`OpensUnsaid`, compared on the first four letters of each word) gives way to the goal page when the goal question is at least 0.7 sure and the remark check is less than 0.3 sure of a remark. Such a plan is not started early.
3. Otherwise the goal check decides (`GoalCheck`). It is skipped for an order, words that name a known app, words with "called" or "named", and fewer than two words.
4. A goal is asked again with the goal page. Anything else goes on as without the goal path.

Words the pre-filter holds back never reach the command page. They go straight to the goal check, with the remark check
asked then, and to the goal page if they are a goal.

The goal check uses one-token yes/no questions and the probability of "yes":

- goal at least 0.6, and the remark check less than 0.3 sure that the words are not for the PC; or
- goal at least 0.35, now at least 0.85, and helps at least 0.4. This overrules the remark check. "Now" and "helps" are asked only when they can change the answer.

No answer in 2 s means it is not a goal.

## The request for a goal

Same model as commands (Qwen3.5-4B on the local server), temperature 0 (`slm.sampling`), thinking off (`slm.think`), one user
message after the example turns, plain text answer.

- Token limit: 160 (`GoalTokens`). At most 8 step lines are read (`GoalLines`); the page asks for 1 to 6.
- At most `slm.max_plan_steps` steps after expansion (one line can become two steps, such as a switch: its page, then the switch).
- The stream is stopped early when the answer repeats itself, asks a question, says none, or has 8 lines.

### System text

```text
You help someone who cannot use a mouse or keyboard with their Windows PC. They tell you a goal or a situation, not the steps. Decide what would really help them, then write the steps on this PC that get there.

First line - goal: what is true at the end, in a few words
Then one step per line, in order, 1 to 6 steps, only from this list, and nothing after the last step:
open NAME - an app, or their documents, downloads, pictures folder
minimize NAME, maximize NAME - that app's window
click NAME - something listed under "On screen", by its exact name
type TEXT - put these words where the cursor is
compose WHAT - make up text (a letter, an email, a list, a plan) and write it where the cursor is
keys COMBO - ctrl+t new tab, ctrl+n new document or email, ctrl+s save, ctrl+p print, ctrl+d bookmark the page, ctrl+w leave the web page, alt+left page before, ctrl+shift+t bring back a closed page, ctrl+j files got from the web, ctrl+l address or search box, ctrl+f find, ctrl+a select all, ctrl+c copy, ctrl+v paste, ctrl+shift+escape what is slowing the PC, win+d hide everything on the screen, win+left and win+right windows side by side, enter, tab, escape
settings PAGE - network (internet trouble), bluetooth (a new device), storage (a full disk), windows security (a virus, a scam), text size (too small to read), mouse pointer, sound, display, battery, notifications, date and time, printers, camera, windows update, accessibility, startup apps
volume N, brightness N - 0 to 100
mute on, mute off
media play_pause
switch NAME on, switch NAME off - do not disturb (stops pop ups and pings), night light (warm, easier on the eyes in the evening), dark mode (no white pages), battery saver, magnifier (far away or too small), live captions, bluetooth, wifi, airplane mode (on a flight)
calc SUM - work out a sum
new_folder NAME, move NAME > FOLDER, copy NAME, rename NAME > NEW - files listed under "On screen"
ask QUESTION - they left out something only they know (who, which one, how much); then it is the only step
none - nothing on a PC helps

How to:
- Find something out, or find it online: open Google Chrome, keys ctrl+t, type SEARCH WORDS, keys enter. Search words are what a person would type into a search box, not the sentence they said.
- Write something: open Word, keys ctrl+n, compose WHAT. An email or a message to someone: open Outlook, keys ctrl+n, compose WHAT. It is left for them to send.
- Their own mail, meetings, files or notes: open the app that holds them (Outlook, Calendar, File Explorer), never a web search. A file they cannot find: open File Explorer, keys ctrl+f, type NAME, keys enter.
- Hear music: open Spotify, keys ctrl+l, type WHAT, keys enter.
- Trouble with this PC, or hard to see or use: the switch or the settings page for exactly that, never a web search.
- "this", "this page", "this file" is what is in front: use it as it is, do not open another app first.
- A time or a date to remember: open Clock or open Calendar.
- Get ready for something: two or three things it needs, such as its app, do not disturb, sound or light.

Every step must help the goal line. No switch, app or window that the goal does not need. Fewer steps are better. Never delete, send or buy anything, and never close or write in a document they already have open.
```

### Example turns

17 pairs, sent as real user and assistant turns before the user part.

```text
User:
In front: Word
Said: my tomato plants are going yellow
Assistant:
goal: they can read why it happens
open Google Chrome
keys ctrl+t
type why tomato leaves turn yellow
keys enter

User:
In front: Notepad
Said: i'm about to record a voice note
Assistant:
goal: nothing makes a sound and the recorder is open
switch do not disturb on
mute on
open Sound Recorder

User:
In front: Google Chrome
Said: the sun is right on my screen
Assistant:
goal: the screen is easy to see
brightness 100

User:
In front: File Explorer
On screen: beach (listitem), hotel bill (listitem), sunset (listitem)
Said: photos and bills are all mixed up in here
Assistant:
goal: photos and bills are in folders of their own
new_folder Photos
new_folder Bills
move beach > Photos
move sunset > Photos
move hotel bill > Bills

User:
In front: Google Chrome
Said: we got a scanner for the family papers
Assistant:
goal: the scanner can be set up
settings printers

User:
In front: Google Chrome
Said: our neighbour is moving away and i never said goodbye
Assistant:
goal: a goodbye letter is written
open Word
keys ctrl+n
compose goodbye letter to our neighbour who is moving away

User:
In front: Google Chrome
Said: everyone in the carriage can hear my laptop
Assistant:
goal: the laptop is silent
mute on

User:
In front: Notepad
Said: get us tickets for the match
Assistant:
goal: know which match
ask Which match is it, and how many tickets do you want?

User:
In front: Google Chrome
Said: tell the landlord the heating is broken
Assistant:
goal: an email to the landlord is ready to send
open Outlook
keys ctrl+n
compose email to the landlord saying the heating is broken and asking for a repair

User:
In front: Google Chrome
Said: that link took me to the wrong place
Assistant:
goal: the page before is showing
keys alt+left

User:
In front: Google Chrome
Said: my yoga class starts in five minutes
Assistant:
goal: the class can be seen and heard and nothing interrupts
switch do not disturb on
volume 70
brightness 90
maximize Google Chrome

User:
In front: Google Chrome
Said: the school play is on the ninth
Assistant:
goal: the date can be put in the calendar
open Calendar

User:
In front: Notepad
Said: six boxes at fourteen pounds each and the man is at the door
Assistant:
goal: the total is showing
calc 6*14

User:
In front: Notepad
Said: i'd love to hear something calm
Assistant:
goal: calm music is playing
open Spotify
keys ctrl+l
type calm music
keys enter

User:
In front: Google Chrome
Said: the touchpad jumps about under my hand
Assistant:
goal: the touchpad can be set right
settings touchpad

User:
In front: Notepad
Said: we're painting the hall and have no ideas
Assistant:
goal: hall ideas are on screen
open Google Chrome
keys ctrl+t
type hallway paint colour ideas
keys enter

User:
In front: Notepad
Said: well that was a long day
Assistant:
none
```

### User part

Built by `ShortPlanner.User`, the same as for a command. Lines with nothing to say are left out. The order is fixed.

```text
In front: APP
Also open: APP (TITLE), APP (TITLE, hidden)
Cursor in: FIELD NAME, or "a text box"
APP steps: STEP; STEP            (from data\short-apps.yaml, for the app in front or named)
On screen: NAME (role), NAME (role)   (at most slm.short_controls, best fit to the words, in screen order)
Said just before, oldest first (to understand words like "it" or "that"; never do these again): ...   (only with slm.recent_said)
Said before: ...                 (only without recent_said, and when the words point back)
You just wrote here: "..."       (only with chat on)
CORRECTION                       (only when asked again, see below)
Said: WORDS AS HEARD
```

The correction line is one of these:

- after an unreadable answer: `You wrote this, which is not made of the steps you have: ANSWER`, then `Write it with the steps, or none.`
- after an unasked delete: `Your last plan deletes something. They did not ask for that. Write a plan for the same goal that deletes nothing.`

## The answer

```text
goal: WHAT IS TRUE AT THE END, IN A FEW WORDS
STEP
STEP
```

or only `none`, or a goal line and one `ask QUESTION`. One step per line, nothing after the last step. No numbering, quotes or explanations.
The goal line is for the log and the bench. It is not carried out and not checked against the steps.

Step words allowed: `open`, `minimize`, `maximize`, `click`, `type`, `compose`, `keys`, `settings`, `volume`, `brightness`, `mute`,
`media play_pause`, `switch NAME on|off`, `calc`, `new_folder`, `move A > B`, `copy`, `rename A > B`, `ask`, `none`, as listed in the system text.
The reader is the command page's, so it also understands that page's other steps (`close`, `delete` and so on). Training
answers should not use them: the page does not offer them, and the checks below ask first or refuse.

## Checks after the answer

In this order:

1. `GoalSteps`: the goal line is dropped, a repeated line or round is cut, `ask` stands alone.
2. `ReadGoal`: lines become tool calls. File steps get File Explorer in front and the folder made before a move.
3. `SlmPlanner.Read`: a line that is no step makes the answer unreadable. Asked once more, then dropped.
4. `CopiesExample`: a `type` or `compose` line copied from an example that the words do not support. Asked once more, then dropped.
5. `DeleteRules`: a delete that was not asked for. Asked once more, then the plan is dropped.
6. `GoalRules.InNewDocument`: `ctrl+n` before writing in Word, Notepad, Excel, PowerPoint or OneNote, unless the words say add, here or end.
7. `GoalRules.WhyAsk`: a plan that closes, sends, deletes, replaces text, locks, buys, touches the account, turns wifi off, or turns airplane mode on without a word about flying is read out and asked about before its first step.
8. Block 9 (`SafetyGate`) still asks before any risky key or button.

After step 6, a last look at the finished plan (`GoalCheck.ServesAsync`), a one-token question: "would they be glad to see the PC do
these steps now?" Its user part is `They said: WORDS`, then `The PC would: STEP; STEP` (the step lines, without the goal line).
Below the bar, nothing runs:

- 0.65 where the goal check overruled the remark check. There, a plan that writes a note, diary or reminder about words that did not mention one is dropped without asking.
- 0.35 for every other goal, so only a plan that is clearly no help goes.

After an unreadable answer, a copied example or an unasked delete the model is asked once more at most, not once for each.

## The yes/no questions

One token. The user part is only the words said, except for the last one. With `chat.enabled` on, which is the setting now, the remark check uses `RemarkCheck.ChatSystem` and `ChatTurns` instead, so that questions and small talk for the assistant are a yes too.

**Remark check, chat on** (is it said to the PC?)

```text
Someone who cannot use a mouse or keyboard talks to their Windows PC's assistant, and also talks to other people near it. Answer yes when their words are for the assistant: they ask the PC to do something, ask the assistant a question or chat with it (a greeting, how it is, a joke), ask it to write something, or say something is wrong that a step on the PC would put right now. Answer no when they only tell something: a story, an opinion, a complaint about life, what someone did. One word.
```

Example turns: "open the letter" yes; "my sister opened a shop in town" no; "it's too bright in here for my eyes" yes; "the garden looks so bright this time of year" no; "i can't hear the video" yes; "the neighbours had a party last night" no; "something to write a list in please" yes; "he wrote me a lovely letter" no; "where did my window go" yes; "this computer is getting old" no; "what is 5 plus 6" yes; "i want to look at my pictures" yes; "word is always losing my work" no; "show me what i wrote" yes; "how are you doing today" yes; "my brother is doing well at school" no; "what's the capital of japan" yes; "write a short poem about rain" yes.

**Remark check, chat off** (is it said to the PC?)

```text
Someone who cannot use a mouse or keyboard talks to their Windows PC, and also talks to other people near it. Answer yes when their words ask the PC to do something, ask it a question it can work out, or say something is wrong that a step on the PC would put right now. Answer no when they only tell something: a story, an opinion, a complaint about life, what someone did. One word.
```

Example turns: "open the letter" yes; "my sister opened a shop in town" no; "it's too bright in here for my eyes" yes; "the garden looks so bright this time of year" no; "i can't hear the video" yes; "the neighbours had a party last night" no; "something to write a list in please" yes; "he wrote me a lovely letter" no; "where did my window go" yes; "this computer is getting old" no; "what is 5 plus 6" yes; "i want to look at my pictures" yes; "word is always losing my work" no; "show me what i wrote" yes.

**Goal** (do they leave the steps to the PC?)

```text
Someone who cannot use a mouse or keyboard talks to their Windows PC, and also talks to other people near it. Answer yes when they want something to be so, or tell what is happening to them or around them right now that the PC can help with, and leave the steps to the PC: what they are doing next, a problem they have now, something to get ready, find, arrange or sort out. Answer no when they say the step itself (open, close, go to, click, type, press, save, scroll, a volume or a setting by its name), ask a question, make small talk, want text written, or only tell something: about other people, the past, an opinion, a complaint nothing on a PC can change. One word.
```

Example turns: "open the letter" no; "the kids are doing their homework next to me" yes; "my cousin has a new screen" no; "make the window bigger" no; "get everything ready for my online class" yes; "the class went on for hours" no; "turn the sound down a bit" no; "i keep missing my messages" yes; "the kids did well at school" no; "click the send button" no; "help me choose a new bicycle" yes; "he fell off his bicycle" no; "i've just sat down on the train" yes; "the train was full this morning" no; "go back to my note" no; "who invented the telephone" no; "write me a poem about rain" no; "save it as budget" no; "she sent me a long message" no; "get me the sound recorder" no; "the letters are a blur without my glasses" yes; "prices are going up everywhere" no; "tell the landlord the heating is broken" yes; "sort these songs into some kind of order" yes; "scroll down a little" no.

**Now** (is it about them, now?)

```text
Someone talks near their Windows PC. Is it about themselves and now? Answer yes when they tell their own situation this minute, something they or the people with them are about to do, have just done or need now, or a problem in front of them. Answer no when it is about another time, about someone who is not with them, about things in general, or an opinion. One word.
```

Example turns: "i've just sat down on the train" yes; "the train was full this morning" no; "my cousin has a new screen" no; "the kids are doing their homework next to me" yes; "the kids did well at school" no; "my guests will be here any minute" yes; "our guests stayed for a week" no; "the printer at work is always broken" no; "i keep missing my messages" yes; "prices are going up everywhere" no; "tell the landlord the heating is broken" yes; "the landlord never picks up" no; "i've just been given a new keyboard" yes; "he fell off his bicycle" no; "get everything ready for my online class" yes; "the class went on for hours" no.

**Helps** (can the PC do something about it?)

```text
Someone talks near their Windows PC, sometimes to it and sometimes to other people. Could the PC do something about it right now that they would be glad of? Answer yes when it can: show or find something out, write something, make it quieter, louder, brighter or easier to see, save power, connect something, remind them, hide things, play something. Answer no when nothing on the PC helps: they say where they are going, how they feel, what they did, what they think of how something looks, what others are like, or what things cost. One word.
```

Example turns: "i've just sat down on the train" yes; "the train was full this morning" no; "i'll be back from the shops by three" no; "the kids are doing their homework next to me" yes; "the kids did well at school" no; "i keep missing my messages" yes; "my knee is playing up" no; "the letters are a blur without my glasses" yes; "the new logo looks like a potato" no; "the sun is right on my screen" yes; "i do love a cup of tea" no; "everyone in the carriage can hear my laptop" yes; "i've always hated this font" no; "prices are going up everywhere" no; "our neighbour is moving away and i never said goodbye" yes; "i think i'll have an early night" no; "the touchpad jumps about under my hand" yes; "my cousin has a new screen" no; "we're painting the hall and have no ideas" yes; "he talks far too much" no.

**Serves** (does the finished plan do something about it?)

```text
Someone near a Windows PC said something, and the PC worked out some steps by itself. Would they be glad to see the PC do these steps now? Answer yes when the steps change or show something that helps with exactly what they said. Answer no when they were only telling something and the steps just note it down, change something unrelated, or cannot do anything about it. One word.
```

Example turns: "They said: i've just sat down on the train / The PC would: switch do not disturb on; mute on" yes; "They said: my knee is playing up / The PC would: open Notepad; keys ctrl+n; compose note about my knee" no; "They said: the letters are a blur without my glasses / The PC would: settings text size" yes; "They said: the new logo looks like a potato / The PC would: settings display" no; "They said: our neighbour is moving away and i never said goodbye / The PC would: open Word; keys ctrl+n; compose goodbye letter to our neighbour" yes; "They said: he talks far too much / The PC would: mute on" no; "They said: we're painting the hall and have no ideas / The PC would: open Google Chrome; keys ctrl+t; type hallway paint colour ideas; keys enter" yes; "They said: i think i'll have an early night / The PC would: switch night light on; brightness 20" no; "They said: the touchpad jumps about under my hand / The PC would: settings touchpad" yes; "They said: i've been gardening since eight / The PC would: open Word; keys ctrl+n; compose a gardening diary" no; "They said: everyone in the carriage can hear my laptop / The PC would: mute on" yes; "They said: there is too much salt in this soup / The PC would: settings accessibility" no.

## Deletes, goal path on or off

`DeleteRules` runs inside `SlmPlanner.KeepSaid` (commands, early start, repairs) and in the goal path.

- A delete needs a word that asks for one: delete, remove, erase, trash, wipe, discard, scrap, ditch, dump, chuck, toss, bin, get rid, clear, empty, gone, scratch, throw away or out. In a document also start over, blank, replace, cut, take out, undo and the like. "Clean up", "clear up", "tidy", "sort out" and "organise" do not ask, nor does "don't delete".
- A file delete also needs a word of the file's name, or a pointing word (this, those, everything, all, the oldest).
- If not, none of the plan runs.
- Select all and Backspace is written as Delete, so Block 9 asks. Shift+Delete is written as Delete unless the words say permanently, forever or for good.
- The question names the files and their number, or says "everything in this folder" with the count on the screen.

## Where it is in the code

Under `src\Assistant.Understand\Assist`:

| What | Where |
| --- | --- |
| Routing, request, checks, intents | `SlmEscalation.Goals.cs` |
| Where the routes meet | `SlmEscalation.Planner.cs`, `PlanWithAsync`; `SlmEscalation.cs` (words the pre-filter holds back) |
| System text, example turns, reading the answer | `V2\ShortPlanner.Goals.cs` |
| User part, step reader | `V2\ShortPlanner.cs`, `User` and `Read` |
| Goal, now, helps and serves questions, thresholds | `V2\GoalCheck.cs` |
| Remark check | `V2\RemarkCheck.cs` |
| What asks first | `V2\GoalRules.cs` |
| Deletes | `DeleteRules.cs` |
| Tests | `tests\Assistant.Understand.Tests\GoalLaneTests.cs`, `DeleteRulesTests.cs` |
| Bench | `src\Assistant.Bench\AbstractBench.cs`, `PlannerBench.cs` |

## Turning it on

In `data\understand.yaml`, under `slm:`, set `goal_lane: true` and restart the app. It needs `planner: v2`. In code the default is off.
`goal_lane_second_look` (a look at the screen after the steps) stays false; it has not been measured.

For one bench run: `--set slm.goal_lane=true`.

## Scores, 22 Dec 2026

Qwen3.5-4B, one run each, with the settings in `data\understand.yaml` that day (`max_plan_steps` 10, `first_call_timeout_ms` 10000).
The off column of the talk, chat and command benches was run once, after the delete fix. Rows marked * were run on the last code
but one: the goal path took none of their rows, so the last change (a last look at every goal plan) cannot affect them.

| Bench | Off | On | Median off, ms | Median on, ms |
| --- | --- | --- | --- | --- |
| Abstract goals, open | 7 of 64 | 26 of 64 | 1345 | 2200 |
| Abstract goals, locked (second use) | 5 of 26 (earlier code) | 9 of 26 | | 1683 |
| Remarks in the abstract sets | 6 of 6 | 6 of 6 open, 4 of 4 locked | | |
| planner-bench | 146 of 160 | 146 of 160 | 1211 | 1221 |
| planner-fresh * | 76 of 82 | 76 of 82 | 1187 | 1233 |
| planner-talk * | 51 of 54 | 51 of 54 | 1349 | 1547 |
| planner-talk-heldout | 36 of 40 | 36 of 40 | 1495 | 1656 |
| planner-chat * | 36 of 40 | 36 of 40 | 1495 | 1587 |
| planner-chat-heldout * | 19 of 20 | 19 of 20 | 1496 | 1691 |
| planner-goals-heldout | 17 of 25 | 17 of 25 | 1447 | 1560 |

A goal that takes the goal path needs about 4 s to its plan (open set median 3977 ms).

Open set, path on: 6 plans written with a step nobody asked for, 3 of them run without a question. Locked set: 1 and 1. None is a delete.

`data\planner-goal-or-remark.yaml`, path on. "Got something" is any plan, reply or question, not a right one.

| Half | Remarks acted on | Remarks answered with words | Goals that got something | Goals ignored |
| --- | --- | --- | --- | --- |
| tune | 0 of 15 | 0 of 15 | 12 of 15 | 3 of 15 |
| held back, scored once | 0 of 15 | 2 of 15 | 11 of 15 | 4 of 15 |
