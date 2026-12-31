# Samples (train)

Heard -> answer, with the menu item it means. One full prompt at the end.

## amount

- [Notepad, short, field plain_text] "go down eight times" -> 7 (scroll down)
- [Teams, short, field none] "please scroll six down" -> 7 (scroll down)
- [Teams, full, field none] "move fifteen lines down" -> 7 (scroll down)
- [Teams, short, field none] "go down 14 times" -> 7 (scroll down)
- [Paint, full, field none] "go twenty up" -> 6 (scroll up)
- [Outlook, short, field rich_text] "down by five thanks" -> 7 (scroll down)
- [Chrome, full, field none] "go 19 up" -> 6 (scroll up)
- [Edge, full, field plain_text] "scroll up two lines" -> 6 (scroll up)

## app_name

- [, app_name, field ] "give me spot ify" -> Spotify (Spotify)
- [, app_name, field ] "i want to go to slack" -> Slack (Slack)
- [, app_name, field ] "open up excel sheet" -> Excel (Excel)
- [, app_name, field ] "toggle to out look" -> Outlook (Outlook)
- [, app_name, field ] "take me to figma" -> Figma (Figma)
- [, app_name, field ] "let me see telegram" -> Telegram (Telegram)
- [, app_name, field ] "show discord window" -> Discord (Discord)
- [, app_name, field ] "boot up ms paint" -> Paint (Paint)

## assistant

- [Spotify, full, field none] "i want to dictate now" -> 0 (0)
- [Calculator, full, field none] "let me dictate" -> 0 (0)
- [Settings, full, field none] "stop everything" -> 0 (0)
- [Outlook, short, field none] "umm let me dictate" -> 0 (0)
- [WhatsApp, full, field none] "dont listen now" -> 0 (0)
- [Notepad, full, field none] "go back to normal mode" -> 0 (0)
- [Settings, short, field none] "type exactly what i say" -> 0 (0)
- [Notepad, full, field none] "go to sleep now" -> 0 (0)

## cant_do

- [WhatsApp, short, field other] "clear my browsing history" -> 0 (0)
- [Chrome, full, field none] "count the words" -> 0 (0)
- [Teams, full, field none] "call mom" -> 0 (0)
- [VS Code, full, field none] "connect my bluetooth headphones" -> 0 (0)
- [VS Code, short, field none] "open the third email only" -> 0 (0)
- [Word, short, field rich_text] "transfer money to rahul" -> 0 (0)
- [Chrome, full, field none] "connect my phones hotspot" -> 0 (0)
- [Chrome, full, field none] "turn on dark mode" -> 0 (0)

## captions_changes

- [VS Code, full, field none] "ok so no more captions" -> 10 (captions off)
- [Settings, short, field none] "turn the captions off right now" -> 10 (captions off)
- [Outlook, full, field none] "please can you enable captions now" -> 9 (captions on)
- [Settings, short, field none] "hide the captions" -> 10 (captions off)
- [Edge, short, field plain_text] "subtitles off" -> 19 (captions off)
- [Notepad, full, field plain_text] "okay now show me the subtitles please" -> 18 (captions on)
- [Paint, short, field none] "go ahead and show the corrections" -> 8 (show changes)
- [Teams, full, field none] "turn the captions on" -> 9 (captions on)

## control

- [Claude, full, field none] "push the sidebar button" -> 50 (click Collapse sidebar)
- [Teams, full, field none] "can you click pin for me na" -> 35 (click Pin for me)
- [Spotify, full, field none] "choose queue" -> 12 (click Queue)
- [Paint, full, field none] "just close it without saving" -> 12 (click Don't save)
- [VS Code, full, field none] "go to the config yaml folder" -> 68 (go to config.yaml)
- [Settings, full, field none] "could you please click on accessibility" -> 38 (go to Accessibility)
- [Notepad, full, field none] "go into the editor field" -> 25 (go to Text editor)
- [Notepad, full, field none] "open up meeting notes txt" -> 36 (go to meeting notes.txt)

## control_on_short

- [Teams, short, field none] "show me the attach choices" -> 0 (0)
- [Terminal, short, field none] "hit the maximize button" -> 0 (0)
- [VS Code, short, field none] "press on new terminal" -> 0 (0)
- [Claude, short, field markdown] "follow the voice link" -> 0 (0)
- [Word, short, field none] "hmm can you press justify" -> 0 (0)
- [Claude, short, field none] "please can you show debugging" -> 0 (0)
- [Notepad, short, field none] "press the settings button" -> 0 (0)
- [Calculator, short, field none] "keep the calculator on top" -> 0 (0)

## field_edit

- [Chrome, short, field none] "the field before this" -> 0 (0)
- [Notepad, full, field plain_text] "paste here" -> 14 (paste)
- [Chrome, short, field plain_text] "go back one change" -> 15 (undo)
- [WhatsApp, full, field other] "the box before" -> 9 (previous field)
- [Edge, full, field none] "can you please control v" -> 0 (0)
- [Chrome, short, field none] "now go to the next line" -> 0 (0)
- [VS Code, short, field terminal] "select all the text" -> 11 (select all)
- [Edge, short, field none] "undo my last change" -> 0 (0)

## filler

- [Notepad, short, field plain_text] "oh no" -> 0 (0)
- [Settings, short, field none] "okay" -> 0 (0)
- [Chrome, full, field plain_text] "achha" -> 0 (0)
- [Paint, short, field none] "i dont know" -> 0 (0)
- [Paint, short, field none] "ok" -> 0 (0)
- [Outlook, full, field none] "cool" -> 0 (0)
- [Word, short, field none] "let me see" -> 0 (0)
- [Outlook, full, field rich_text] "not you" -> 0 (0)

## follow_up

- [Claude, full, field none] "same thing" -> 5 (go back)
- [VS Code, full, field none] "uh so once more" -> 38 (go to Problems)
- [Chrome, full, field none] "a bit more please" -> 0 (0)
- [Notepad, full, field none] "same thing" -> 5 (go back)
- [Chrome, full, field none] "press it again" -> 19 (click New Tab)
- [Settings, short, field none] "do it again" -> 5 (go back)
- [VS Code, full, field none] "one more time" -> 14 (click New Terminal (Ctrl+Shift+`))
- [VS Code, short, field code] "same again" -> 5 (go back)

## lists

- [Claude, short, field markdown] "lets do a numbered list" -> 21 (start numbered list)
- [Edge, short, field plain_text] "next line in list thanks" -> 20 (next item)
- [Chrome, full, field plain_text] "begin numbered list" -> 21 (start numbered list)
- [Notepad, full, field plain_text] "ok so start a bullet list na" -> 20 (start list)
- [Notepad, full, field plain_text] "start a list here" -> 20 (start list)
- [Claude, short, field markdown] "remove the indent" -> 22 (outdent)
- [Word, full, field rich_text] "make a bullet list quickly" -> 20 (start list)
- [Claude, short, field markdown] "move it back to the left" -> 22 (outdent)

## missing

- [Terminal, short, field terminal] "push the dont save button" -> 0 (0)
- [Paint, short, field none] "i need to drop down signature" -> 0 (0)
- [Word, short, field none] "click in resolution right now" -> 0 (0)
- [Notepad, full, field none] "could you take me to windows" -> 0 (0)
- [Outlook, short, field none] "pick kesariya quickly" -> 0 (0)
- [PowerPoint, short, field rich_text] "hit add new tab" -> 0 (0)
- [Settings, short, field none] "can you push the resize button" -> 0 (0)
- [Paint, full, field none] "click maximize button" -> 0 (0)

## multi_step

- [Calculator, short, field none] "close all the windows" -> 0 (0)
- [File Explorer, full, field none] "make it bold and underline it" -> 0 (0)
- [Paint, short, field none] "open a new tab and go to youtube" -> 0 (0)
- [VS Code, full, field none] "i want to reply and attach the file" -> 0 (0)
- [Paint, full, field none] "close this and open notepad now" -> 0 (0)
- [Teams, short, field none] "copy this and paste it in word" -> 0 (0)
- [Outlook, full, field none] "make it bowled and underline it" -> 0 (0)
- [Teams, short, field none] "send this to rahul on whatsapp" -> 0 (0)

## other_app

- [Claude, full, field none] "can you press clothes on audacity" -> 0 (0)
- [Chrome, short, field none] "fold up the chrome menu on the task manager thanks" -> 0 (0)
- [Terminal, short, field none] "yes please save on the snipping tool" -> 0 (0)
- [VS Code, full, field code] "can you shut the file menu on sound recorder" -> 0 (0)
- [VS Code, short, field none] "hit numbering for me in zoom meetings" -> 0 (0)
- [Settings, short, field none] "hmm pull down the multiple menu on calculator" -> 0 (0)
- [Spotify, full, field none] "wait dont close on slack" -> 0 (0)
- [PowerPoint, short, field none] "hit sorter on adobe acrobat" -> 0 (0)

## question

- [PowerPoint, short, field rich_text] "can you help me" -> 0 (0)
- [Chrome, full, field none] "whats the weather like" -> 0 (0)
- [Outlook, short, field none] "what commands can i say" -> 0 (0)
- [WhatsApp, short, field other] "can you help me" -> 0 (0)
- [Word, short, field rich_text] "why is it so slow" -> 0 (0)
- [Word, full, field none] "did it work" -> 0 (0)
- [Spotify, full, field none] "what is the capital of australia" -> 0 (0)
- [Edge, short, field none] "are you listening" -> 0 (0)

## room

- [Notepad, short, field none] "close the curtains its too bright" -> 0 (0)
- [Settings, full, field none] "can someone pick up the phone" -> 0 (0)
- [Settings, short, field none] "move the chair a little to the left" -> 0 (0)
- [Word, full, field none] "keep the bag on the table" -> 0 (0)
- [Settings, short, field none] "pass me the remote" -> 0 (0)
- [VS Code, full, field none] "turn the ac down a bit" -> 0 (0)
- [Settings, short, field none] "turn the ac down a bit" -> 0 (0)
- [Word, full, field none] "uh so can someone pick up the phone" -> 0 (0)

## scroll

- [Settings, short, field none] "go higher" -> 8 (scroll up)
- [Teams, full, field none] "scroll it up" -> 6 (scroll up)
- [Chrome, short, field none] "little bet down please" -> 7 (scroll down)
- [Chrome, full, field plain_text] "will you move the page up" -> 6 (scroll up)
- [VS Code, short, field terminal] "okay show me the part above" -> 6 (scroll up)
- [Claude, short, field markdown] "i want to see whats below" -> 7 (scroll down)
- [Notepad, full, field plain_text] "quickly push the page up" -> 6 (scroll up)
- [VS Code, short, field terminal] "ok so go to the bottom" -> 7 (scroll down)

## self_correction

- [Edge, full, field plain_text] "next field oh no previous field" -> 21 (previous field)
- [WhatsApp, full, field other] "previous field i mean the next one" -> 8 (next field)
- [VS Code, short, field none] "close this no i mean minimize" -> 6 (minimise window)
- [Teams, short, field none] "minimise it no close it" -> 3 (close window)
- [VS Code, short, field code] "outdent actually indent" -> 21 (indent)
- [Chrome, short, field none] "scroll down actually upwards only" -> 6 (scroll up)
- [Word, short, field rich_text] "minimise it actually close this" -> 3 (close window)
- [Teams, full, field none] "scroll down no go up" -> 6 (scroll up)

## talk

- [Chrome, full, field none] "bus goes back at five" -> 0 (0)
- [File Explorer, short, field none] "i lost my place in the book" -> 0 (0)
- [Chrome, short, field plain_text] "the shop opens at ten" -> 0 (0)
- [Claude, full, field none] "i like the captions you wrote for instagram" -> 0 (0)
- [Outlook, full, field none] "i switched to a new phone last month" -> 0 (0)
- [Paint, short, field none] "the tab key on my keyboard is stuck" -> 0 (0)
- [Calculator, full, field none] "please pick up some milk on the way" -> 0 (0)
- [Claude, full, field none] "up and down the whole day" -> 0 (0)

## vague

- [Notepad, full, field none] "the other one" -> 0 (0)
- [Spotify, short, field none] "the other one" -> 0 (0)
- [Paint, short, field none] "that one" -> 0 (0)
- [VS Code, short, field none] "do it" -> 0 (0)
- [Outlook, short, field none] "i need to do that thing we did" -> 0 (0)
- [File Explorer, full, field none] "make it work" -> 0 (0)
- [Terminal, full, field none] "use that" -> 0 (0)
- [PowerPoint, full, field rich_text] "change it" -> 0 (0)

## window_app

- [Word, full, field none] "previews page" -> 5 (go back)
- [Calculator, short, field none] "i want to make it go down to the taskbar" -> 4 (minimise window)
- [Edge, short, field none] "back to the earlier page" -> 5 (go back)
- [Chrome, full, field plain_text] "do one thing take me back" -> 5 (go back)
- [Notepad, short, field none] "let me see adobe acrobat" -> 2 (switch to <app>)
- [Claude, short, field none] "toggle to media player thanks" -> 2 (switch to <app>)
- [Chrome, short, field none] "open spot ify please right now" -> 1 (open <app>)
- [Outlook, short, field none] "start discord" -> 1 (open <app>)

## One whole example

```text
SYSTEM:
You help a voice-control assistant for people who cannot use a mouse or keyboard.
The user said something the command grammar did not understand. Pick what they meant
from the numbered MENU. The user may say a menu item in other words: "hit the send button"
is "click Send", "go down a bit" is "scroll down".
Answer with the menu number and nothing else.
Answer 0 if the words are not a request to the computer (talking to someone, dictating
text, thinking aloud) or nothing on the menu fits.
Example answers: 6 or 0

USER:
APP: Settings, window "Settings"
FOCUSED FIELD: none
MENU:
1. show changes
2. open <app>
3. switch to <app>
4. scroll down
5. captions off
6. minimise window
7. captions on
8. scroll up
9. close window
10. go back
RECENT COMMANDS: scroll Settings
HEARD: "go higher"

ASSISTANT:
8
```
