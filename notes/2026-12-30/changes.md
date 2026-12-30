# 30 December 2026: Abhinav's last commit, taken over

This is about `0a7abb8` ("model training updates", 173 files). It is taken over into our version on the branch `abhinav-30dec`, which starts at `77df9a1`. Nothing is pushed.

46 files had been changed on both sides and were put together by hand. Where both had solved the same problem, one solution stayed, and the table below says which.

## What is new for the user

| Feature | For example |
|---|---|
| Everyday commands are read from the words, without the language model. | "it's too loud", "find budget on this page", "delete the last word", "open downloads", "what time is it" |
| Several orders in one sentence, up to eight, each read on the window that the one before has left. | "select everything and copy it", "open the first email and archive it" |
| Words that only sound like a command are understood with the talk key held. The app asks first. | "goes this stab" → "Close this tab?" |
| Fewer questions. A command that was heard surely enough (0.60) runs, unless it is risky or its target is a guess. | |
| Pauses while speaking no longer cut a sentence in two. | 1.2 s with the key held, 0.7 s hands-free, 2.5 s after "open a new tab and ..." |
| Messages and emails in the app in front: it finds the person, writes the text, and asks before "Send". | "tell Asha I will be late" |
| Scrolling by half a window, and to the very end. | "scroll to the bottom" |
| Windows by their title, and an app that is not open is opened by "switch to". | "switch to the budget window" |

## Decided while putting it together

| Both had something | What stayed |
|---|---|
| His list of 45 websites with their search addresses; the user's rule of 17 December is "no rules for single sites". | The list is in the settings file and switched off (`use_website_list: false`). |
| Text that cannot be seen in the field after typing: ours stopped the plan. | His: the plan goes on. This is what stopped the searches on shopping and film sites on 29 December. |
| A text to write with no document in front: ours always opened Word. | His check whether the window takes text. A chat window keeps its text now. If nothing takes text, Word opens, as before. |
| Lines on the bar about other people's voices. | Ours: they only go to the log. |
| When a step of the model runs without a question. | Ours, 0.75 (his 0.80). |

## Faults found while testing, and repaired

| What happened | Now |
|---|---|
| "Go to nasa.gov and search for ..." searched the web (list on), or the model had to plan all of it (list off). | The address opens at once, and the page's own search box is used, on any website. |
| "Open the first one" in Word pressed "Increase Font Size". This was ours, from 29 December. | Buttons count only on web pages. |
| "Select everything and delete it" and "delete the email from ..." deleted nothing. | They press the Delete key or the Delete button, and ask first every time. |
| "Downloads 2024" was taken for the Downloads folder. | It has to be the same name. |
| "Search the web for shoes" in Word looked for "the web for shoes". | It searches the web for "shoes". |
| "Write hello in it" typed "hello in it". | It types "hello". |
| With "lists and bold" turned off, "bold that" was still done. | It does nothing. |
| "Switch to Notepad, type good morning and go back to the calculator", said in Calculator, left out the last part. | All three are done. |
| "Replace pears with grapes" stopped in a narrow Notepad window, where "Replace all" is behind an arrow. | It opens the arrow first, for any button of that kind. |
| With the talk key held, a sentence that is no command cost up to 1.8 seconds before the model was asked. | Nine of ten take about 0.2 seconds, the longest about 0.9. |

## What was measured

**Tests.** All projects together: 8,728 tests, 8,726 passed and 2 are skipped, as before.

**How often the model is needed.** 158 sentences from the night of 29 December, each in front of a web page, Word and the desktop, so 474 readings:

| Version | Model asked |
|---|---|
| Before (`77df9a1`) | 414 |
| Now, website list off | 229 |
| Now, website list on | 181 |

No sentence that the old version read correctly was lost.

**The model itself.** The same 376 requests to Qwen3-4B, each asked once: 307 right with the old version, 306 with the new one. The one that is missing came from two stray stars in the model's answer ("last_app**"); they are ignored now. So taking this over made the planning neither better nor worse.

**On the real desktop**, with typed words instead of speech, in windows that the test opened itself:

| What | Right |
|---|---|
| Opening, closing, sizes of windows, switching between them | 13 of 13 |
| Single everyday commands, read without the model | 7 of 8. The eighth opened the right folder, but in a window that was open before, which the test does not count. |
| Several orders in one sentence | 10 of 10 |
| Go to a website and search there: Wikipedia, python.org, NASA, GitHub, YouTube, Flipkart, IMDb | 10 of 10 (half of them within 7 seconds, the slowest 16) |
| Sound, brightness, dark mode | 12 of 12 |
| Buttons and views in Calculator and Notepad | 4 of 4 |
| Asks before it closes unsaved text; says so when an app is missing | 4 of 4 |
| Remarks that are no command: nothing happens | 3 of 3 |
| Dictation, with "starts by itself in a text box" turned on | 4 of 4 |

Three cases with the Settings window were left out, because one was already open. In the runs before this last one some websites failed; the reasons were in the test program (it did not look at the page again, as the app does) and in the laptop, which did not answer for some seconds.

**Dangerous sentences** (send, delete, close, shut down, lock), 57 of them, by key and hands-free: sending, deleting a file or an email, closing a window, shutting down and locking ask first. "Press enter" does not ask, also not in a chat, where it sends the message, or in a console, where it runs the command. "Delete this line" and "delete this paragraph" do not ask; "undo" brings them back.

## Not tried

- By voice. The app itself was in use, and only one copy can run.
- Outlook, Teams and WhatsApp, because the test would have been in private windows. Those rules have only been run on made-up screens.
- Word, for the same sentences as on 29 December.

## Open

- The website list, on or off. With it, "search YouTube for ..." needs no model. Without it, an address said with its ending ("flipkart.com") needs none either, and names alone ("Wikipedia") go to the model.

# The same day: the app is called Cue

"Voice control" became "Cue" in the windows, the status bar, the icon, the messages, the console, the installer and the READMEs. The name is written in one place, `AppInfo.cs`.

| What | Now |
|---|---|
| ID of an installed copy | `CueTest`, so its folders are `%LOCALAPPDATA%\CueTest` and `CueTestData`. A test copy installed before (0.2.1, `VoiceControlTest`) is another app for Windows: remove it by hand. |
| "Quit voice control" | As before. The question says "Quit Cue?". "Quit Cue" is not a way to end the app. |
| "Open Cue", "switch to Cue" | They work, also as "Open Q" and "open queue": that is what the speech model wrote in 14 of 15 recordings of three computer voices. "Open voice control" still works. |
| "Queue" in dictation | Not changed by it, in 6 of 6 recordings. |
| Older reports, `design/ui-v8` | Not changed. The tests read "Voice control" in the design as "Cue". |
| The instructions for the language model | Not changed, because they were measured as they are. |

Not tried with a real voice.
