# Demo sheet

22 sentences, about 7 minutes. Say them as they stand here. Speak normally, and wait until the bar is done before the next one.

I ran all of it on your laptop, with a computer voice. The last four full runs had 22, 15, 22 and 21 right. In the two weaker ones the laptop itself hung for 20 to 30 seconds. That is why the first three points below matter most.

## Before the demo (20 minutes)

1. **Restart the laptop first of all**, and plug it in. Don't leave this out: at the end of the night even the smallest program took more than five minutes to start.
2. **Turn off Energy saver:** Settings, System, Power & battery. It is on, and it slows the laptop down.
3. **Quit Wispr Flow** (its icon next to the clock, Quit). It listens too, and uses more processor time than any other program.
4. Close Notepad, WhatsApp, Teams, Outlook and the Task Manager, so that nothing private shows up.
5. Open **Chrome** with one empty tab. If it asks "Restore pages?", close that box with its X.
6. Open **Word** with an empty document. If a blue box about pasting shows up, click "Got it".
7. Start the app in the project folder. The first start takes a minute or two:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\app.ps1
   ```

8. In the app's window: Settings, General, turn **on** "Show the bar". It is off at the moment, and without it nobody sees what was heard.
9. In the app's window: Settings, Face and hands, turn it **off**. It is on, and your face can trigger something while you talk. I didn't test this part.
10. Set the sound to about 60%.
11. **Say all sentences once in your own voice.** If it goes well, record the screen while you do it (Snipping Tool, the camera button). That video is your plan B.

## While you talk to the audience

The app hears that, too, and may take it for a request. **Tap the right Shift key twice** before you explain something: it stops listening. Tap it twice again to go on. The bar shows which it is. Try this once in the rehearsal, I couldn't test the key.

## Part 1: the web, without hands

| Say | What happens | What you can tell them |
|---|---|---|
| Switch to dark mode | Everything turns dark. | A good first effect. |
| Switch to Chrome | Chrome comes to the front. | |
| Go to Wikipedia and look up the Taj Mahal | The article opens. | One sentence, four steps. |
| Go to architecture and design | It jumps to that part. | It reads what is on the screen. |
| Find the word marble on this page | The word is marked, "1/33". | |
| Go to YouTube and search for Taj Mahal documentary | The list of videos. | Works on sites it was never told about. |
| Open the first video | The film plays. | It found the list by itself. |
| It's too loud in here | It gets quieter. | You never said "volume". |
| Pause it | The film stops. | |

## Part 2: writing, without a keyboard

| Say | What happens | What you can tell them |
|---|---|---|
| Switch to Word | Word comes to the front. | |
| Open a new document | An empty page. | |
| Write a short paragraph about why the Taj Mahal is so famous | A heading and a paragraph, after about 8 seconds. | The speech model and the language model both run on this laptop, not in the cloud. |
| Make it just two sentences | It is written again, shorter. About 6 seconds. | It knows what "it" is. |
| Now add three facts about it as a bulleted list | Three bullets below, the text stays. | |
| Select everything and make it bigger | The letters grow. | |
| The weather is really lovely today | **Nothing is done.** The bar may answer kindly. | It tells talking from commands. |

## Part 3: it understands a problem

| Say | What happens | What you can tell them |
|---|---|---|
| My mouse pointer is too small | The right page of Settings opens. | You name the problem, not the setting. |
| How much space is left on my laptop | The storage page with the free space. | |
| Open the calculator and work out 18 percent of 2450 | 441. | |
| Close this window | It asks "Close ...?" | It asks before it closes a window, sends or deletes something. |
| No | The window stays. | |
| Switch to light mode | Everything turns light. | A good end. |

The pages of Settings show **your name and your private e-mail address**. If you don't want that, leave out the first two sentences of part 3.

## More that worked, for questions from the audience

- Go to github.com and search for speech recognition. Then: Open the second result.
- Go to nasa.gov and search for the James Webb telescope. Then: Open the first result.
- Go to imdb.com and search for Inception. Then: Open the first result.
- Go to nationalgeographic.com and search for penguins
- Look up the weather in Delhi tomorrow
- Search Wikipedia for black holes
- Write a birthday message for my grandmother. Then: Make it a bit shorter.
- Open the calculator and work out 1250 divided by 5
- What is 15 percent of 3400
- Write a packing list for a weekend in the mountains. Then: Make it shorter. Then: Undo that.
- How do I make my screen darker. Afterwards: Set the brightness to 70.

## Better not

- **Google Maps:** it shows the places you looked up lately.
- **BBC and other news:** you don't know what the headlines are.
- **Notepad:** it opens your old notes with everything selected.
- amazon.in: I am not allowed to test it, so I don't know how it does.
- "Show me the cheapest ones first", "Put the title in the middle", "My laptop is so slow today": they go wrong or do too much.
- "What is the capital of France?": it only searches the web.
- Numbers on the screen can't be seen in a Teams or Zoom share, only on a projector.

## If something goes wrong

- Say **stop**. That ends everything at once.
- "The language model didn't answer in time" or "The window in front doesn't answer": the laptop was slow for a moment. Say the sentence again.
- To a question say **yes** or **no**, not "yeah".
- If YouTube shows an advertisement, talk on until it is over. "Skip" doesn't work.
- If "Open the first video" picks the wrong one, say the title of the video you see.
- If the app hangs, quit it and start it again as in step 7. Word and Chrome stay open.
