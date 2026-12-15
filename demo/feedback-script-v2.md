# Feedback mode: test script v2

Written 15 Dec 2026, after the first four feedback sessions. It covers every kind of error seen so far:
names, the first and last word of a dictation being cut, words that sound alike (send / sent), number and time
formatting, product names, short replies, and long dictation.

Read the **Say** column exactly as written, numbers included, so we know what you said. **Should come out as**
is what Block 7 should type when every word is heard right.

> **Style to confirm before scoring:** amounts are written here with Indian grouping (₹1,29,990,
> ₹1,20,00,000), as decided on 11 Dec. Block 7 types ₹129,990 and ₹12,000,000 today. If you choose
> "₹1.2 crore" for crore amounts, change lines A6 and B4 to match.

Part A is also in [feedback-script-v2.tsv](feedback-script-v2.tsv) (id, say, expected), which
`tools/feedback-report/score_script.py` and the console's `report` score sessions against. Change both together.

## Part A: one line per press (Notepad)

Hold the talk key for the whole line, then pause. Don't fix anything until all 25 lines are done.

| # | Say | Should come out as | Tests |
| --- | --- | --- | --- |
| A1 | Priya will send the report on Monday. | Priya will send the report on Monday. | P at the very start (was "Riya"), send |
| A2 | Please book four tickets for two weeks from now. | Please book four tickets for two weeks from now. | four / for, two / to, small numbers stay words |
| A3 | The parcel was sent to Karthik in Hyderabad. | The parcel was sent to Karthik in Hyderabad. | sent, name, city |
| A4 | Rahul and Ananya will join the call at quarter to eight. | Rahul and Ananya will join the call at 7:45. | "will join" (was "joined"), quarter to |
| A5 | Um, the budget is two point five lakh rupees. | The budget is ₹2.5 lakh. | filler dropped, decimal lakh |
| A6 | The flat costs one crore twenty lakh rupees. | The flat costs ₹1,20,00,000. | crore + lakh, Indian grouping, costs |
| A7 | Each laptop costs one lakh twenty nine thousand nine hundred ninety rupees. | Each laptop costs ₹1,29,990. | long amount, grouping |
| A8 | Sales grew by five percent in twenty twenty six. | Sales grew by 5% in 2026. | percent, year |
| A9 | Call me on nine eight four five double zero seven one three six. | Call me on 9845007136. | phone number, "double" |
| A10 | The meeting is at half past ten in room two zero four. | The meeting is at 10:30 in room 204. | half past, digits said one by one |
| A11 | Let's meet at three thirty in the afternoon in conference room B. | Let's meet at 3:30 in the afternoon in conference room B. | time followed by more words (was "330") |
| A12 | The train leaves at nine thirty pm on the fifth of March. | The train leaves at 9:30 PM on the 5th of March. | pm, date |
| A13 | We ordered twenty three chairs and seven tables. | We ordered 23 chairs and seven tables. | big number to digits, small stays a word |
| A14 | Doctor Sandeep Chaudhary will visit Bengaluru next Friday. | Dr. Sandeep Chaudhary will visit Bengaluru next Friday. | long name, Friday as the last word |
| A15 | Lakshmi and Neha are waiting near the elephant statue. | Lakshmi and Neha are waiting near the elephant statue. | waiting, elephant (11 Dec misses) |
| A16 | Please save the file before you leave early for lunch. | Please save the file before you leave early for lunch. | save, leave early, lunch as the last word |
| A17 | Arjun lives on the second floor of B four zero two. | Arjun lives on the second floor of B402. | ordinal stays a word, flat number, floor |
| A18 | One of them said it would take two three days. | One of them said it would take two three days. | number words that must stay words |
| A19 | Order twenty ThinkPad X1 Carbon laptops and four Yoga Slim seven laptops. | Order 20 ThinkPad X1 Carbon laptops and four Yoga Slim 7 laptops. | product names (was "Yugoslav seven") |
| A20 | Their office is over there, near Pune station. | Their office is over there, near Pune station. | their / there |
| A21 | The Diwali bonus will be paid with the November salary. | The Diwali bonus will be paid with the November salary. | Indian word, month |
| A22 | Thank you. | Thank you. | short (was "Thanks, Lane") |
| A23 | Yes, please. | Yes, please. | short |
| A24 | Noted. | Noted. | one word on its own |
| A25 | Remind Rahul about the meeting on Friday the nineteenth. | Remind Rahul about the meeting on Friday the 19th. | first words (were dropped), ordinal date |

When all 25 are done, fix every wrong word, colored or not, and ✓ any colored word that is right.

## Part B: long dictation (Word, about 3 minutes)

This tests correcting text from earlier in a long dictation. Open a blank Word document. Dictate the passage a
sentence or two per press, at a normal pace, saying the commands in *italics* where they appear. **Don't fix
anything while dictating.** When you reach the end:

1. Fix every wrong word in the whole document, starting from the top.
2. Save the document (File → Save As, e.g. `feedback-B-<your name>.docx`) and keep it with the session file.

### Say

Good morning everyone. This is a quick update on the Pune office move. *new paragraph*

Priya and Karthik visited the new building on Friday. The office is on the fourth floor of Tower B, and the
rent is two point five lakh rupees a month, which is about twelve percent more than we pay today. The landlord
wants a deposit of eighteen lakh rupees by the fifteenth of January. *new paragraph*

Here is what we still need. *start a numbered list* thirty five desks and seventy chairs *next item* two meeting
rooms with screens *next item* a pantry with a coffee machine *end list*

Ananya has asked three vendors for quotes. The lowest one is one crore twenty lakh rupees for the full fit out,
and the work should take around six weeks. If we sign before Christmas, the team can move in by the second week
of February twenty twenty seven. *new paragraph*

Please send your comments to Rahul before Wednesday evening. You can also call him on nine eight four five
double zero seven one three six. He is waiting for the final numbers from finance, so try to reply by half past
five. *new paragraph*

On the IT side, Sandeep will order twenty ThinkPad X1 Carbon laptops and four Yoga Slim seven laptops for the
design team. Each ThinkPad costs one lakh twenty nine thousand nine hundred ninety rupees. We will move everyone
to Windows eleven at the same time. *new paragraph*

Lakshmi suggested that we celebrate with lunch on the first day. Neha will book a table for forty people at the
restaurant near the elephant statue at one fifteen. *new paragraph*

That is all for now. Thank you, and have a good weekend.

### Should come out as

Good morning everyone. This is a quick update on the Pune office move.

Priya and Karthik visited the new building on Friday. The office is on the fourth floor of Tower B, and the
rent is ₹2.5 lakh a month, which is about 12% more than we pay today. The landlord wants a deposit of ₹18 lakh
by the 15th of January.

Here is what we still need.

1. 35 desks and 70 chairs
2. Two meeting rooms with screens
3. A pantry with a coffee machine

Ananya has asked three vendors for quotes. The lowest one is ₹1,20,00,000 for the full fit out, and the work
should take around six weeks. If we sign before Christmas, the team can move in by the second week of February
2027.

Please send your comments to Rahul before Wednesday evening. You can also call him on 9845007136. He is waiting
for the final numbers from finance, so try to reply by 5:30.

On the IT side, Sandeep will order 20 ThinkPad X1 Carbon laptops and four Yoga Slim 7 laptops for the design
team. Each ThinkPad costs ₹1,29,990. We will move everyone to Windows 11 at the same time.

Lakshmi suggested that we celebrate with lunch on the first day. Neha will book a table for 40 people at the
restaurant near the elephant statue at 1:15.

That is all for now. Thank you, and have a good weekend.

(How the numbered list looks depends on the app. When scoring, only check that each item is on its own line
with the right words.)

## What each part tells us

- **Part A:** every line has a known answer, so word errors can be counted automatically, colored or not. That
  shows how many errors the colors catch, which the tester's fixes alone can't show.
- **Part B:** whether the tester can find and fix errors far back in a long document, and what the formatting
  does over a real passage. Until the review tools exist, the saved document is compared with the session file
  afterwards.
