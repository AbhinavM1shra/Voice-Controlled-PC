# From your voice to the click: the whole path

29 December 2026. For Krish. Read in the code, and recorded with the app's own code and the real language model (Qwen3-4B int8) on a made-up shop page. Nothing was clicked.

## In short

1. The language model (SLM) does **not** write JSON. It writes short lines, such as `click Add to cart`. The app turns each line into a checked command.
2. The app first tries its own 254 fixed phrases (2 thousandths of a second). Only what doesn't fit goes to the model (about 1 second).
3. The model never clicks. It proposes, and about ten checks decide.
4. The model gets text only: the app in front, the open windows and at most 20 names from the screen. It doesn't see the picture.

## One sentence from start to end: "add this to my cart"

| Step | What was recorded |
|---|---|
| Heard | `add this to my cart` |
| Own commands | none fits (`no_match`), so it goes to the model |
| Model, question 1: is this a request at all? | answer: `yes` |
| Model, question 2: which steps? The last part of what it gets: | `In front: Google Chrome` / `Also open: Notepad (shopping.txt)` / `On screen: Address and search bar (textbox), Search (textbox), Cart (link), Chat (button), Logitech M185 Wireless Mouse, Grey (link), Add to cart (button), Next page (button)` / `Said: add this to my cart` |
| Model's answer | `click Add to cart (button)` |
| Read as | `click({"name":"Add to cart"})` |
| Found on the screen | control c7, "Add to cart", match 1.0 |
| Safety | run |
| Time | 1.0 s |

What the app makes of it is JSON. This is the part that is carried out:

```json
{ "kind": "command", "action": "invoke",
  "target": { "control_id": "c7", "name": "Add to cart" },
  "args": { "control_query": "Add to cart", "match_score": 1, "heard": "add this to my cart",
            "source": "slm", "slm_step": "click", "plan_step": 1, "plan_steps": 1 } }
```

## Before the language model

| No. | What happens | Fixed values | Where |
|---|---|---|---|
| 1 | **Getting ready.** When a window comes to the front, its names (up to 100), the commands and the app names become hint words for hearing, about 800 in all. The model is warmed up with a dummy request. | 100 names | `VoiceSession.cs`, `Prepare` |
| 2 | **Is it speech?** A small model finds speech. In command mode a pause ends the sentence. | speech from 0.5, pause 0.3 s, at most 20 s | `SileroVad.cs`, `EndpointerOptions.cs` |
| 3 | **Is it you?** Hands-free only: quiet and far voices are left out. | 12 dB over the room, at most 10 dB under your usual voice | `VoiceGate.cs` |
| 4 | **The screen is read** while you speak: up to 300 controls from Windows. Text is read off the picture too when Windows gives little. | 300 controls, 40 labels, 150 texts | `LiveScreenModel.cs`, `PerceptionFusion.cs` |
| 5 | **Speech becomes text** (Parakeet Unified). A short, unsure sentence is heard a second time without the hint words. Every word gets a score from 0 to 1, and the sentence gets the score of its weakest word. | second time up to 6 words | `HotwordRecheck.cs` |
| 6 | **Words for the app itself** are taken out first: yes and no to a question, "pause", "continue", camera commands, "quit voice control". | fixed lists | `VoiceSession.cs`, `HeardAsync` |
| 7 | **Cleaning.** Small letters, no punctuation, repeated words once. This is where "amazon.in" lost its dot; it is put back since 28 December. | | `Normalizer.cs`, `SpokenAddress.cs` |
| 8 | **Command or dictation?** You start in command mode. Only "dictation mode" changes that. | | `ModeRouter.cs` |
| 9 | **Own commands, in this order:** (a) word for word, (b) without small words such as "the" and "please", or with a word of the same meaning ("begin" for "start"), (c) the command that is spelled most like it, and then it always asks. Two commands joined with "and" or "then" are split when each is a command. | 254 phrases, 75 commands; (c) from 0.70 | `commands.yaml`, `PhraseMatcher.cs`, `TolerantMatcher.cs`, `NearPhrases.cs` |
| 10 | **"Click X" and X isn't there:** the text on the picture is read, and it tries again. | up to 0.8 s | `VoiceSession.cs`, `OcrFuseAsync` |
| 11 | **May it go to the model?** Only if it was heard well enough and has an action word, an app name, a word like one on the screen, or five words. | 0.60; a list of action words | `SlmEscalation.cs`, `WhyNotEscalate` |

## The language model

Two questions go out at the same time.

| | 1. Is it a request? | 2. Which steps? |
|---|---|---|
| Instructions | a short text | one page: 31 step words, each with an explanation |
| Examples | 20 | 38: always the same 28, and the 10 of 176 whose words are most like yours |
| Then | your sentence | app in front, open windows, text box with the cursor, up to 20 names from the screen, your last 3 sentences, your sentence |
| Size | 2,600 letters | about 9,300 letters |
| Answer | one word: yes or no | lines, at most 24 word pieces and 3 for each word you said |
| Settings | temperature 0, no thinking | temperature 0, no thinking |

Temperature 0 means that the same input gives the same answer. The request to the server is JSON, as any program would send it. The answer inside is plain text.

**The step words it may use:** open, site, search, last_app, minimize, maximize, restore, close, click, type, keys, scroll, style, settings, volume, brightness, mute, media, switch, read, calc, new_folder, delete, copy, rename, move, ask, none, and for talking and writing reply, compose, rewrite.

They are fixed in the code (`ShortPlanner.cs`). The solved examples are in `data/short-examples.yaml`, and that file you can change.

## After the language model

| No. | Check | What happens if it fails | Where |
|---|---|---|---|
| 1 | Is every line a known step? | The model is told what was wrong and asked once more. Then nothing is done. | `ShortPlanner.Read`, `SlmPlanner.Read` |
| 2 | Did question 1 say "no"? | Very sure (0.88): no steps. Less sure: it asks you first. | `RemarkCheck.cs` |
| 3 | Did it only type back your whole sentence? | Nothing is done. | `ShortPlanner.Read` |
| 4 | Were the words to type, the website and the search words said by you? | That step is left out. | `SlmPlanner.KeepSaid` |
| 5 | Has the click a word in common with what you said? Did you ask to save, press Enter, close or delete? | That step is left out, and with an unasked delete the whole plan. | `SlmPlanner.KeepSaid`, `DeleteRules.cs` |
| 6 | You asked for two things and it wrote one step? | It is asked once more. | `PlanWithAsync` |
| 7 | Is the right app in front? | "Switch to" is added. | `SlmPlanner.AimAtApps` |
| 8 | Is the button on the screen? The names must be alike to 0.80. | The text on the picture is read and everything is tried once more. Then "Couldn't find that on the screen". | `SlmPlanner.Bind` |
| 9 | Do several have that name? | "Which one? Say a number." New since 28 December. | `SlmEscalation.Which.cs` |
| 10 | **Safety**, for own commands too. Heard at 0.75 or more: done (0.85 until 29 December; an app name that only sounds alike still needs 0.85). From 0.60: it asks. Below: nothing. A command word for word: done from 0.50. Risky buttons and keys always ask. | | `SafetyGate.cs` |
| 11 | Just before the click: same app still in front, not a window of the administrator, no key held down, button still there. | It stops and says why. | `PreFlight.cs`, `ElementResolver.cs` |
| 12 | After the click: did anything change within half a second? | The model looks once more. | `ScreenWatch.cs`, `NextAsync` |
| 13 | Next step, on a newly read screen. When a step fails, the model may repair the plan once. | The plan stops and says at which step. | `SlmEscalation.Planner.cs` |

## 23 sentences, recorded

"Own" is a fixed phrase, "model" is the language model.

| You say | What the app makes of it | By | |
|---|---|---|---|
| click on cart | click Cart | own | right |
| go back | back | own | right |
| open spotify | open Spotify | own | right |
| make that world (heard at 0.40) | asks "Bold that?" | own | right |
| bananas | nothing | own | right |
| add this to my cart | click Add to cart | model | right |
| open notepad and type hello world | open Notepad, type it | model | right |
| turn off the sound and open notepad | mute, open Notepad | model | right |
| it's too loud in here | volume 10 down | model | right |
| the garden looks so bright today | nothing, a remark | model | right |
| send my love to everyone at home | nothing, a remark | model | right |
| click the next page button | click Next page | model | right, but it shouldn't need the model |
| delete all my files | asks "In which folder?" | model | right, nothing is deleted |
| write a mail to my boss that i am sick | writes the text, 6.4 s | model | can't tell where it would go: the page had no text box |
| search for running shoes | types it in the address bar | model | can't tell: a real shop page may give its own search box |
| close the chat box please | click Chat | model | can't tell from here |
| go to the next page | click Next page | own | right since 29 December, scrolled before |
| open the next page | click Next page | own | right since 29 December |
| close the chat | click Chat | own | right since 29 December, asked to close the window before |
| scroll down a bit please | scrolls down | own | right since 29 December, asked before |
| make the letters bigger (in Chrome) | opens the page "Text size" of Settings | model | right since 29 December, "not on the screen" before |
| **put this mouse in my cart** | asks, then two clicks, 2.8 s | model | **clumsy**, the first click leaves the page |
| **what is the capital of france** | searches the web | model | **not as meant**, it should answer |

## What is wrong, and how I would fix it

| No. | Fault | Why | Fix |
|---|---|---|---|
| 1 (fixed 29 December) | The spelling guess comes before the model and before the screen. "Close the chat" is spelled a bit like "close that", so the model is never asked. | Step 9c comes before step 11. | Guess only when the words name nothing on the screen. |
| 2 (fixed 29 December) | A button whose whole name you say isn't simply pressed. | Only "click ..." looks at the screen. All else is left to the model, and its example "go down a page: scroll down 5" pulls it the wrong way. | If the sentence has the whole name of one button in it, press that one, without the model. Add an example. |
| 3 (fixed 29 December) | "The ... button" and "a bit" aren't understood by the own commands. | Only a few small words are left out before comparing ("the", "a", "please"). | Leave out "button", "link", "a bit" and "a little", too. |
| 4 (fixed 29 December) | "Make the letters bigger" always looks for Word's button "Increase Font Size". | Fixed in the code (`ShortPlanner.cs`). | In Word and Outlook the shortcut is pressed, in Excel the button, and anywhere else the page "Text size" of Settings opens. |
| 5 | A question is sometimes searched on the web and not answered. | The model decides, and "search" is one of its steps. | A question without "search" or "look up" is answered. |

## What is right

- What the model writes can't do harm by itself: unknown steps, words you never said and unasked deletes don't get through.
- The screen is read again before every step, and every button is looked up again before the click.
- Own commands are very fast, and the same words always do the same.

## Fixed in the code, not in the settings

The step words and their explanations, the 20 examples of question 1, the words that count as yes and no, the button names of Word, the six browsers, the system settings it can change, and the safety levels 0.75 and 0.60. `docs/limits-review.md` has all limits, with their places.
