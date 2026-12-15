# Feedback mode: test script

Feedback experiment 1 (dictation only), 15 Dec 2026. You dictate twelve sentences, and the
feedback panel shows which words the model was unsure of. You fix whatever came out wrong, and
every fix is logged, so we can see whether the colours point at the words that need fixing.

## Before you start

- **What is saved:** the words you dictate, and what you do to them, go to one file:
  `demo/output/feedback/<session>.jsonl`. The console prints its name at the start. Nothing else is
  written, and microphone audio is never saved.
- Close anything you would not want typed into by mistake.

## Run

1. Start the voice console in feedback mode:

   ```powershell
   dotnet run --project src/Assistant.Voice -- --feedback
   ```

   (With the SDK in `%USERPROFILE%\.dotnet`:
   `powershell -ExecutionPolicy Bypass -File scripts\run.ps1 --feedback`.)
2. Open **Notepad**, click into the page, and say **"dictation mode"** (hold Right Shift while you
   speak). The feedback panel is at the bottom right of the screen.
3. Say each sentence below, one at a time. Hold Right Shift for the whole sentence and speak
   normally. Pause for a moment after each one.
4. After each sentence, look at the panel and the page:
   - **Red** (red background, solid underline): the model was unsure of the word.
   - **Yellow** (yellow background, dotted underline): it was fairly sure, or the word came out
     differently without the on-screen names to help. Hover over a word to see its confidence.
5. Fix every word that came out wrong, in whichever way you like:
   - **In the page:** type over it, delete it, or retype it. This is logged on its own.
   - **On the panel:** click the word, which selects it in the page, then press **🗑 Delete**,
     **✗ Wrong** or **✓ Right**. If the panel says *text moved*, the word is no longer where it
     was typed, and nothing was done.
   - **With the hotkey:** select the wrong words in the page and press **Ctrl+Alt+W**. They are
     marked wrong.
6. If a word is coloured but **right**, click it on the panel and press **✓ Right**.
7. When the twelve are done, do the same in **Word** if you can (a new blank document).
8. In the console, type `report` and press Enter to see the numbers, then type `quit`. The report
   is printed again at the end.
9. Send us the file the console named at the start, and tell us anything that surprised you.

## The sentences

| # | Say | Should come out as |
| --- | --- | --- |
| 1 | Please call Rahul on Friday morning. | Please call Rahul on Friday morning. |
| 2 | Priya sent the report to the whole team yesterday. | Priya sent the report to the whole team yesterday. |
| 3 | The project budget is five lakh rupees. | The project budget is ₹5 lakh. |
| 4 | Our revenue crossed two crore this year. | Our revenue crossed 2 crore this year. |
| 5 | Let's meet on Friday at three thirty in the afternoon. | Let's meet on Friday at 3:30 in the afternoon. |
| 6 | My phone number is nine eight seven six five four three two one zero. | My phone number is 9876543210. |
| 7 | Rahul and Priya will join the call at four fifteen. | Rahul and Priya will join the call at 4:15. |
| 8 | We ordered twenty three chairs and seven tables. | We ordered 23 chairs and seven tables. |
| 9 | Send twelve hundred rupees to Priya by Monday. | Send ₹1,200 to Priya by Monday. |
| 10 | The flat costs one crore twenty lakh rupees. | The flat costs ₹12,000,000. |
| 11 | Thank you. | Thank you. |
| 12 | Remind Rahul about the meeting on Friday the nineteenth. | Remind Rahul about the meeting on Friday the 19th. |

"Should come out as" is what the dictation formatting makes of the words when they are heard
right. Small numbers stay words ("seven tables"), and amounts in crore and lakh are written as
the full number (sentence 10).

## Good to know

- In feedback mode, a sentence the model is very unsure of is still typed (normally it is held
  back or dropped). That is on purpose, so you can see it in red and fix it.
- The panel shows the last five dictations. A dictation in an app whose text the panel cannot
  read shows its words in grey with the reason. You can still mark those with ✗ and ✓.
- Ctrl+Alt+W belongs to the voice console while it runs. If another program already has it, the
  console says so at the start.
