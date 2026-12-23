# Field test: 100 spoken commands (screen perception, Week 4)

This is a script of 100 commands across the demo apps. Say them in order, then run the report. The report sets the OCR
settings in `data/understand.yaml` (`perception:`) from what really happened. It takes about 30 minutes.

## Before you start

1. Close other apps so the demo apps start fresh. Sign in to Edge.
2. Start a fresh log section: `dotnet run --project src/Assistant.Voice` (no `--no-ocr`). Every run gets its own
   session id, so the report can pick out just this run with `--last`.
3. Keep this page on a second screen or on paper, not in front of the app you are talking to.
4. Tick the **Wrong** box for any command that ran but did the wrong thing (clicked the wrong button, typed into
   the wrong place). The log can see "asked", "dropped" and "failed", but only you can see "done, but wrong".

Say each command once. If it is not caught, say it once more and tick **Again**. Do not rephrase: the point is to
measure the phrase as written. Words in *italics* are notes, not things to say.

## Notepad (1–14)

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 1 | open notepad | ☐ | ☐ |
| 2 | dictation mode | ☐ | ☐ |
| 3 | the quick brown fox jumps over the lazy dog | ☐ | ☐ |
| 4 | new line | ☐ | ☐ |
| 5 | voice control makes the computer easier to use | ☐ | ☐ |
| 6 | command mode | ☐ | ☐ |
| 7 | select all | ☐ | ☐ |
| 8 | copy | ☐ | ☐ |
| 9 | click Edit | ☐ | ☐ |
| 10 | click Find | ☐ | ☐ |
| 11 | press escape | ☐ | ☐ |
| 12 | show numbers | ☐ | ☐ |
| 13 | click 3 *(any number shown on a menu)* | ☐ | ☐ |
| 14 | press escape | ☐ | ☐ |

## Calculator (15–30)

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 15 | open calculator | ☐ | ☐ |
| 16 | click seven | ☐ | ☐ |
| 17 | click plus | ☐ | ☐ |
| 18 | click eight | ☐ | ☐ |
| 19 | click equals | ☐ | ☐ |
| 20 | click clear | ☐ | ☐ |
| 21 | click open navigation | ☐ | ☐ |
| 22 | click Scientific | ☐ | ☐ |
| 23 | click open navigation | ☐ | ☐ |
| 24 | click Programmer | ☐ | ☐ |
| 25 | show numbers | ☐ | ☐ |
| 26 | *a number on the "HEX" row, e.g.* 12 | ☐ | ☐ |
| 27 | click open navigation | ☐ | ☐ |
| 28 | click Standard | ☐ | ☐ |
| 29 | click history | ☐ | ☐ |
| 30 | minimize window | ☐ | ☐ |

## Word (31–52)

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 31 | open word | ☐ | ☐ |
| 32 | click Blank document | ☐ | ☐ |
| 33 | heading one | ☐ | ☐ |
| 34 | quarterly update | ☐ | ☐ |
| 35 | new paragraph | ☐ | ☐ |
| 36 | normal text | ☐ | ☐ |
| 37 | sales grew in every region this quarter | ☐ | ☐ |
| 38 | select that | ☐ | ☐ |
| 39 | bold that | ☐ | ☐ |
| 40 | click Insert | ☐ | ☐ |
| 41 | click Table | ☐ | ☐ |
| 42 | press escape | ☐ | ☐ |
| 43 | click Layout | ☐ | ☐ |
| 44 | click Margins | ☐ | ☐ |
| 45 | press escape | ☐ | ☐ |
| 46 | click Home | ☐ | ☐ |
| 47 | start bulleted list | ☐ | ☐ |
| 48 | first point | ☐ | ☐ |
| 49 | next item | ☐ | ☐ |
| 50 | second point | ☐ | ☐ |
| 51 | exit list | ☐ | ☐ |
| 52 | click Review | ☐ | ☐ |

## PowerPoint (53–68)

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 53 | open powerpoint | ☐ | ☐ |
| 54 | click Blank Presentation | ☐ | ☐ |
| 55 | click Click to add title *(the placeholder)* | ☐ | ☐ |
| 56 | dictation mode | ☐ | ☐ |
| 57 | team offsite plan | ☐ | ☐ |
| 58 | command mode | ☐ | ☐ |
| 59 | click New Slide | ☐ | ☐ |
| 60 | click Design | ☐ | ☐ |
| 61 | show numbers | ☐ | ☐ |
| 62 | click *a number on a theme* | ☐ | ☐ |
| 63 | click Transitions | ☐ | ☐ |
| 64 | click Morph | ☐ | ☐ |
| 65 | click Slide Show | ☐ | ☐ |
| 66 | click From Beginning | ☐ | ☐ |
| 67 | press escape | ☐ | ☐ |
| 68 | undo | ☐ | ☐ |

## Settings and File Explorer (69–82)

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 69 | open settings | ☐ | ☐ |
| 70 | click Bluetooth and devices | ☐ | ☐ |
| 71 | go back | ☐ | ☐ |
| 72 | click Personalization | ☐ | ☐ |
| 73 | click Colors | ☐ | ☐ |
| 74 | scroll down | ☐ | ☐ |
| 75 | go back | ☐ | ☐ |
| 76 | click Accessibility | ☐ | ☐ |
| 77 | open file explorer | ☐ | ☐ |
| 78 | click Documents | ☐ | ☐ |
| 79 | click Downloads | ☐ | ☐ |
| 80 | click View | ☐ | ☐ |
| 81 | press escape | ☐ | ☐ |
| 82 | maximize window | ☐ | ☐ |

## Edge and the grid (83–100)

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 83 | open edge | ☐ | ☐ |
| 84 | press control t | ☐ | ☐ |
| 85 | dictation mode | ☐ | ☐ |
| 86 | weather in bengaluru | ☐ | ☐ |
| 87 | press enter | ☐ | ☐ |
| 88 | command mode | ☐ | ☐ |
| 89 | click *a link you can see by its text* | ☐ | ☐ |
| 90 | go back | ☐ | ☐ |
| 91 | show numbers | ☐ | ☐ |
| 92 | *a number on a link* | ☐ | ☐ |
| 93 | show grid | ☐ | ☐ |
| 94 | *a square holding something to click*, e.g. 5 | ☐ | ☐ |
| 95 | *zoom once more*, e.g. 2 | ☐ | ☐ |
| 96 | click 5 | ☐ | ☐ |
| 97 | show grid | ☐ | ☐ |
| 98 | hide grid | ☐ | ☐ |
| 99 | scroll down | ☐ | ☐ |
| 100 | close window *(say yes when asked)* | ☐ | ☐ |

## Talk and act (101–120, 21 Dec 2026)

Hold the talk key unless the row says hands-free. Tick **Wrong** for an answer that is wrong or made up,
text typed in the wrong place, or text that should have been an answer (and the other way round).

| # | Say | Again | Wrong |
|---|-----|:-----:|:-----:|
| 101 | how are you today | ☐ | ☐ |
| 102 | what's the capital of australia | ☐ | ☐ |
| 103 | open notepad and write a thank you note for my birthday party | ☐ | ☐ |
| 104 | make it a bit shorter | ☐ | ☐ |
| 105 | scratch that | ☐ | ☐ |
| 106 | write a shopping list for a picnic | ☐ | ☐ |
| 107 | type see you at six *(typed as said)* | ☐ | ☐ |
| 108 | open calculator and tell me a joke | ☐ | ☐ |
| 109 | open word and write a short poem about the rain *(title and lines in Word)* | ☐ | ☐ |
| 110 | make it more cheerful | ☐ | ☐ |
| 111 | write a letter to my landlord about the broken heating, with a title | ☐ | ☐ |
| 112 | what's the weather like today *(should say it can't check)* | ☐ | ☐ |
| 113 | *in Outlook's message body:* what time is the meeting *(typed, not answered)* | ☐ | ☐ |
| 114 | *in Outlook's message body:* computer what day is it today *(answered, not typed)* | ☐ | ☐ |
| 115 | *hands-free:* how are you doing *(no answer)* | ☐ | ☐ |
| 116 | *hands-free:* computer how are you doing *(answered)* | ☐ | ☐ |
| 117 | *hands-free, within 8 s:* and what's your name *(answered)* | ☐ | ☐ |
| 118 | *hands-free:* my sister wrote me a lovely poem *(nothing)* | ☐ | ☐ |
| 119 | turn the volume down and tell me something interesting | ☐ | ☐ |
| 120 | close window *(say no when asked, or don't save)* | ☐ | ☐ |

## After the run

```
python scripts/field_report.py logs --last
```

The report prints outcomes by control source (UI Automation, `ocr`, `uia_ocr`) and match score, OCR triggers and
timings, the questions asked and the commonest failures. It never prints what you said. Add your **Again** and
**Wrong** counts next to it.

What to change in `data/understand.yaml` under `perception:`:

| What you see | Change |
|---|---|
| Clicks on text read off the screen were right but were asked about or dropped | Raise `ocr_factor` (or `uia_ocr_factor`) by 0.05 |
| Clicks on text read off the screen went to the wrong place (**Wrong** ticks on rows 16–29, 41, 64, 89) | Lower `ocr_factor` by 0.05 |
| OCR ran a lot but added nothing ("reads that added nothing" is most of them) | Raise `unnamed_at_least`, or lower `sparse_below` |
| "click X" missed a control you could see, and the second chance found it | Raise `sparse_below`, or add the app's process name to `always_for` |
| OCR total p95 close to `timeout_ms` | Raise `timeout_ms`, or OCR less often |

Change one setting at a time, run rows 15–30 (Calculator) again, and compare.
