# Night of 29 December 2026: what I changed

You wrote that I may change code and limits as I see fit. This is everything, by subject. It is committed on `abhinav-port`, on this PC only. Nothing was pushed.

I found the faults by talking to the real app on your laptop with a computer voice: whole pieces of work, about 500 sentences in all, on Wikipedia, YouTube, Google, GitHub, NASA, IMDb, BBC, Flipkart, python.org and National Geographic, in Word, Calculator, Settings and the Store.

**How well it does now**

- The demo of 22 sentences, the last four full runs: 22, 15, 22 and 21 right. In the two weaker runs the laptop itself hung for 20 to 30 seconds.
- Sentences it had never heard, four rounds: 62 of 76 right, so about 8 of 10.

## The three that did real damage

| What happened | Now |
|---|---|
| "Select everything and make it bigger" typed "20" over the whole document. | Bigger and smaller are keys. Numbers that nobody said are never typed. |
| "How much battery do I have left" changed the volume, the brightness and the night light. "Is my bluetooth on" switched it on. | A question opens and shows things. It changes nothing. |
| A text for Word went onto the clipboard before Word had read the one before. One line came twice, another one was lost. | Each part waits until the one before stands in the document. |

## Writing

- "Now add three facts" adds them. Before, the whole text was written anew, and half of it was gone.
- "Write a ..." right after another text is a new text, not a change of the last one.
- The last item of a list keeps its bullet.
- "Undo that", "scratch that" and "make it shorter" work after a list, too. Word reads out a dot before each item, so the app didn't know its own words any more.
- "[Name]" and the like no longer stand in letters.
- With no text field in front, Word opens with a new document. Before, the text went nowhere and the bar said done.
- A Word that has just started gets the time it needs. Before, only the heading arrived.
- "Open a new document" is a fixed command.

## Websites

- "Open the first video", "the second result", "the last article": it finds the list on any page by its look. No website is built in. When there is no such list yet, it says so. Before, it pressed some key, and once an old Chrome window came back.
- A site said without its ending ("open Google Maps") is opened. Before, you ended up on the list of search results.
- Sites with only a search button (GitHub, BBC) are searched. When a site has no search of its own, the web is searched on that site only.
- Old words in a search box are replaced ("beaches in goagoogle maps").
- "Look up" and "search" always send the search.
- "Look up the weather in Mumbai" is one search.
- With no browser open, the one you chose in Windows opens.
- An open "find on this page" box no longer gets in the way.

## Understanding

- "Turn it down" and "turn it up a bit" are the volume. "Pause it" is no longer taken for "paste it".
- "Go to the next page", "show me trending games": a thing on the screen whose whole name you say is pressed at once, without the language model.
- "My mouse pointer is too small" and "the text on my screen is too small" open the right page of Settings, also when Word is in front.
- "18%", "2.5" and "3:30" reach the language model as you said them.
- It asks "yes or no?" from 0.75 instead of 0.85. Closing, sending, deleting and paying ask as before.

## Windows

- An app from the Store that has ended can leave an empty frame behind, which still shows its last picture. Keys went into it and the bar said done. Such frames are recognised now, and the app is started properly.
- When a window doesn't answer, the app gives up after 8 seconds instead of 40. (Once it still took 19, while the whole laptop hung.)
- Dark mode no longer reports that "the app doesn't answer".

## For tests only

With recordings in place of the microphone, `ASSISTANT_TEST_LOG` names a log of its own, so that test sentences stay out of yours. What I said before 02:30 is in `logs/voice-log.jsonl`, without the words. What the app did all night is in `logs/act-log.jsonl`.

## Known and not fixed

- "Show me the cheapest ones first" searches for these words.
- Complaints without a clear wish ("my laptop is so slow") can lead to several steps that don't fit.
- "Put the title in the middle" centres the paragraph with the cursor in it.
- "How far is Mumbai from Pune" and other questions of knowledge are searched on the web or dropped, not answered.
- On Google an answer of its own can fill the screen. "Open the first result" then finds nothing until you scroll down.
- Opening a website with no browser open: fixed and tested in the code, not tried on the laptop.
- "Make it shorter" often shortens so little that you hardly see it. "Make it just two sentences" is clear.
- Starting a program took 1 to 46 seconds at times, and more than five minutes at the end of the night. SentinelOne, Symantec and others check each start on this laptop, and my building and testing made it worse. Symantec noted four times that something had called `reg.exe` from PowerShell and left it alone. If IT asks: that was during my tests, but I did not call `reg.exe` myself and don't know what did.
- Seven of the sentences were heard 7 to 21 seconds late while the laptop hung like that. Of the 1,305 on 28 December the longest took 3.8 seconds.

## What I put back on your laptop

My tests had changed the volume, the brightness, the night light and Bluetooth. They are back: volume 100%, brightness 70%, night light off, Bluetooth off, light theme. I closed the Word documents and two Notepad windows with my own test texts, without saving. Your Notepad with its nine tabs is as it was. The Task Manager may still be open: a restart closes it.

## Tests

All 6,692 passed on the final code: Act 895, Understand 2,799, Vision 414, VoicePc 194 (2 more are always skipped), engine 1,021, app 1,369.
