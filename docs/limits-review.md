# What limits the app: a list to review

28 December 2026, 23:58. For Krish. Nothing has been changed. Write "yes", "no" or another value under **Your decision**.

The numbers come from the logs. "This evening" is 28 December from 20:25, with the new speech model: 503 sentences. The log has no words, so it can't tell a command from talk in the room.

## The one that holds the app back most

**The app itself knows only 254 fixed phrases (75 commands). Every other sentence goes to a small language model, Qwen3-4B, which only reads text and doesn't see the screen.**

| | Known phrases | Language model |
|---|---|---|
| Sentences this evening | 244 | 161 |
| Done at once | 43% | **30%** |
| Nothing done, or failed | 38% | **53%** |
| From end of speech to decision | 0.7 s | **1.8 s** |

In our own test the model gets 85% of 780 answers right. This evening it was lower, partly for good reasons: 30 of its 72 "nothing" answers were remarks or questions, and some were faults that were fixed later that evening.

What could change it:

- **Qwen3.5-4B.** The app supports it already. It also sees pictures, so "click the blue icon" could work. In Abhinav's test it got 222 of 242 right (92%), but with other settings and only one round. It is a download of about 3 GB. You decided against it on 23 December.
- **More fixed phrases** for what you say often. They are faster and always do the same.

## A. Too strict or not needed: I would change these

| No. | Limit | Now | Where | What it costs | My proposal | Your decision |
|---|---|---|---|---|---|---|
| 1 | Asks "yes or no?" when it is less sure than this | **0.75 since 29 December** (was 0.85) | `src/Assistant.Act/Safety/SafetyGate.cs:61` | Between 0.75 and 0.85 you said yes 91 times and no 12 times. | 0.75. Risky things still ask. | Done in the night of 29 December, when you left it to me. An app name that only sounds alike still needs 0.85. |
| 2 | An unsure sentence never goes to the language model | below 0.60 | `data/understand.yaml:476`, and again in `SafetyGate.cs:64` | 28 sentences this evening. Known phrases are asked about from 0.10. | From 0.45, and then always ask first. Both places have to change. | |
| 3 | The model's click is thrown away without a word when the button's name shares no word with what you said | on | `data/understand.yaml:404`, `src/Assistant.Understand/Assist/SlmPlanner.cs:1021` | 11 clicks this evening. You only see that nothing happened. | Ask "Click ...?" instead of doing nothing. | |
| 4 | "Close" or "hide" something that is no app: the app looks for an app of that name | always | `SlmPlanner.cs:1837` | Probably the 5 "app not found" in the last run (23:49 to 23:52). | Look on the screen first, then for an app. | |
| 5 | Endings of web addresses it knows | 18 | `data/formatting.yaml:220` | "twitch.tv" or a site with .ca, .store or .shop is no address. | Add the usual ones. | |
| 6 | After "Which one? Say a number", the rest of the request is dropped | always | `src/Assistant.Understand/Assist/SlmEscalation.Which.cs` | "Add this to my cart and go to checkout" does only the first part. New since tonight. | Go on after the number. | |

## B. Perhaps too strict: measure first

| No. | Limit | Now | Where | What it costs | What speaks against changing it | Your decision |
|---|---|---|---|---|---|---|
| 7 | Things on the screen that the language model is told about | 20 | `data/understand.yaml:421` | 24 times "not on the screen" this evening, with up to 231 things there. Many of them had other causes, fixed since. | More is slower. Can be tested without you: 40 against 20. | |
| 8 | One word that isn't known never goes to the model | on | `src/Assistant.Understand/Assist/SlmEscalation.cs:190` | 26 words this evening, 17 of them heard well. | Single words from the room would start things. | |
| 9 | Time to answer a yes or no question | 10 s | `src/Assistant.Act/Execution/ExecutorOptions.cs:15` and `src/Assistant.Engine/BarFeed.cs:28` | 15 questions on 28 December got no answer. | A late "yes" may be meant for something else. | |
| 10 | Keys that always ask first, in every app | 8 | `SafetyGate.cs:96` | 18 yes, 2 no. Ctrl+D only makes a bookmark in a browser, but deletes a file in Explorer. | Has to be set for each app. | |
| 11 | A sentence that sounds like a remark is ignored | 0.75 and 0.88 | `src/Assistant.Understand/Assist/V2/RemarkCheck.cs:12` | 8 sentences this evening. | "It's so bright today" would change the brightness. | |
| 12 | System settings it changes directly | volume, mute, brightness, dark mode, media | `SlmPlanner.cs:74` | Wi-Fi, Bluetooth and night light go the long way through the Settings page. | Each one is some work. | |
| 13 | Names on the screen that help the speech model | 100 | `src/Assistant.Engine/VoiceSession.cs:41` | Not measured. | More names can also make it hear wrong ones. | |
| 14 | Browsers it knows | 6 | `SlmEscalation.Steps.cs:82`, `WebSteps.cs:15`, `ScreenWatch.cs:121` | Only matters for other browsers, such as Arc. | None, but there is little to gain. | |

## C. For safety: I would keep these

| No. | Limit | Now | Where | Why | Your decision |
|---|---|---|---|---|---|
| 15 | Risky buttons always ask: send, delete, pay, close, share, install and more | 38 words | `data/understand.yaml:368` | You said no 17 times and yes 48 times. | |
| 16 | Closing a window always asks | always | `SafetyGate.cs`, `RiskOf` | 55 yes, 8 no. Most apps ask about unsaved work themselves, so this one is a matter of taste. | |
| 17 | "Yeah" is no yes | off | `src/VoicePc.Recognition/Models/ModelCatalog.cs` | The speech model hears "yeah" in noise: 9 of 140 sounds. | |
| 18 | A yes must be heard clearly | 0.50 with the key, 0.65 hands-free | `src/Assistant.Engine/VoiceParts.cs:65` | Somebody else in the room could say yes. | |
| 19 | Quiet and far voices are left out | 12 dB, 10 dB, 0.50 | `src/VoicePc.Recognition/VoiceGate.cs:21` | Keeps other people out. How often it leaves you out wasn't counted. | |
| 20 | Text the model wants to type must have been said | always | `SlmPlanner.cs:1014` | Otherwise it types things you never said. | |
| 21 | Windows run as administrator can't be used | always | `src/Assistant.Act/Resolve/PreFlight.cs:101` | That is a rule of Windows, unless the app itself runs as administrator. | |
| 22 | A plan gets one second try | 1 | `SlmEscalation.Planner.cs:1438` | 19 plans stopped this evening, 9 for an app that wasn't found and 5 for nothing to make bold. A third try wouldn't help. | |

## D. Decided by you, or measured, earlier

| No. | Limit | Now | Where | Your decision |
|---|---|---|---|---|
| 23 | Text labels read from Windows | 40 | `src/Assistant.Act/Platform/Windows/LiveScreenModel.cs:30` | |
| 24 | You have to say "dictation mode" before you dictate | on | `data/understand.yaml:545` | |
| 25 | "Think more" | off | `data/understand.yaml:694` | |
| 26 | A second look at the screen after each plan | off: 3 s became 7 s | `data/understand.yaml:417` | |
| 27 | How alike a name must be to be clicked | 0.80 | `data/understand.yaml:17` | |

## E. From the models and the PC

| No. | Limit | Now |
|---|---|---|
| 28 | Language | English only, as the speech model |
| 29 | Hearing | 0.73 s from the end of speech to the text. The older speech model is about three times as fast, but got 56 of 71 commands right instead of 64. |
| 30 | A command ends after a pause of | 0.3 s |
| 31 | One sentence at most | 20 s |
| 32 | Pictures and icons without a name | can't be found without a model that sees |
| 33 | Games | only text that can be read in the picture |

## What is not in this list

The search found 439 fixed numbers and 109 word lists in the code. The rest are waiting times, sizes, colours, and words for numbers and grammar. I looked through their names, not through each one in use, and none stood out as something that stops you.
