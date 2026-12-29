# A general voice agent: the design I would build from a blank page

29 December 2026. For Krish. A design only, nothing is built. The hearing stays as it is: this begins with the text and ends with the work done.

**The aim:** whatever a person says in their own words is carried out somehow, on any app, as fast as possible, with a model of about 4 billion parameters.

Every number says where it comes from: **measured** here tonight, **read** in a source, or **expected**, which means not tested.

## The design in one picture

```
 always ready:   list of everything usable on the screen, numbered      rules already in the model's memory
                                  |
 text  ->  1 SHORT WAY  ->  2 MODEL, one call  ->  3 CHECK  ->  4 DO IT  ->  5 LOOK  ->  done
           no model          "click 7"             possible?      ladder        changed?
           about 0.01 s      about 0.3 s           dangerous?     of ways          |
                                  ^                                                | no
                                  +------------- "that changed nothing" -----------+
                                                 at most twice, then numbers on the screen
```

Five ideas carry it:

1. **The model points at numbers.** It answers `click 7`, not a name. So nothing has to be compared, guessed or misspelled.
2. **Ten actions, and keys as the one that always exists.** Together they reach everything a mouse and a keyboard reach.
3. **One call, several steps.** The model writes the whole plan at once. Every step is checked just before it runs.
4. **Look, and try another way.** Being right the first time matters less when the app sees that nothing happened.
5. **General skill comes from training, not from a longer prompt.** This is the most important one. The reason is in the measurements.

## What I measured first

82 sentences that no prompt was made for, one round each, Qwen3-4B int8 on your PC. Small differences of three or four sentences mean nothing.

| What the model is given | Right | Time (middle) |
|---|---|---|
| A long page of action words and 38 solved examples (today) | **83%** | 0.55 s |
| The same page, all examples taken out | **45%** | 0.41 s |
| General rules, no examples | 56% | 0.27 s |
| General rules, things on the screen numbered | 60% | 0.27 s |
| The same, 10 examples that show kinds of action, and "there is always a way" | **65%** | **0.28 s** |
| The same, answer forced into JSON | 62% | 1.08 s |
| JSON, and first writing down what is wanted (47 sentences) | 62% | 1.76 s |

What follows from it:

- **You are right about speed.** A short general prompt halves the time.
- **You are right about generality.** General rules beat a long page of special ones when both have no examples: 56% against 45%.
- **But a general prompt alone isn't good enough for a model of this size.** 65% means that one sentence in three goes wrong. Today's examples are a crutch, and it can't just be taken away. It has to be replaced, and training replaces it.
- **No JSON.** Short lines are almost four times faster and no worse.

## What others found

| Who | What they did | What I take from it |
|---|---|---|
| [HobbyLM](https://arxiv.org/html/2610.34582), October 2026 | A model of only 0.5 billion parameters. It reads the Windows control list as text, at most 45 things, and has 12 actions. Trained on about 10,500 examples. 78% exactly right on real app screens and 83% on plans with several steps. | The closest to yours, and the proof that training beats size. Its weak spot: it can't recover from a wrong step. So step 5 is a must. |
| [FunctionGemma](https://ai.google.dev/gemma/docs/mobile-actions), Google | 0.27 billion parameters. 58% right before training for phone actions, 85% after. | The same jump that is missing here. |
| [Home-LLM](https://github.com/acon96/home-llm) | Voice control of a home with small local models. Either a model trained for it, or a general one with examples in the prompt. | There is no third way: examples or training. |
| [UFO2](https://arxiv.org/html/2504.14603v2), Microsoft | Several steps from one call, each checked before it runs. Up to 51.5% less cost for the model. Combines the control list with looking at the picture. | One call for all steps, and a picture only as a help. |
| [Windows-Use](https://pypi.org/project/windows-use/) | Controls Windows from the control list, without a model that sees. | Text is enough for most apps. |
| [Voice Access](https://support.microsoft.com/en-US/Accessibility/windows/voice-access/use-voice-to-interact-with-items-on-the-screen), Microsoft | Numbers on everything, and a grid for what has no number. | The way that is always left. |
| [Home Assistant](https://www.home-assistant.io/blog/2025/09/11/ai-in-home-assistant) | Known commands first, the model only for the rest. | The short way, but learned and not written by hand. |
| [Intel](https://huggingface.co/blog/intel-qwen3-agent) | A tiny helper model drafts the answer: 1.3 times faster on average, with the same graphics chip as yours. | More speed later. |
| [Fara-7B](https://www.microsoft.com/en-us/research/blog/fara-7b-an-efficient-agentic-model-for-computer-use), Microsoft | 7 billion parameters, works only from pictures, about 16 steps for a task. | Good for long tasks on websites, too slow for "click this". |

## The pipeline, step by step

### Always ready, before you speak

- **A list of the screen**, kept up to date while you work: everything that can be pressed, chosen or typed into, with its name, kind and place. Text that can only be seen in the picture is added.
- Each thing gets a number. The model gets the 40 that fit best: first those that share words with the sentence, then those near the cursor.
- **The rules lie in the model's memory already.** They never change, so only the few lines about the screen and the sentence have to be read.

### 1. The short way, without the model

Three general rules. No list of apps, websites or phrases.

| Rule | Example |
|---|---|
| Control words: stop, yes, no, undo, a number | "seven" |
| You say the whole name of exactly one thing on the screen, with or without a verb | "next page", "go to the next page", "click filters" |
| You said the same thing in the same app before, it worked, and you didn't take it back | everything you say often |

The third rule replaces every list of fixed phrases. **The app learns your phrases from what worked.** After some days most of what you say takes the short way.

### 2. The model, one call

It gets the rules, then this:

```
In front: Google Chrome - Wireless mouse
Also open: Notepad (shopping.txt)
Cursor in: nothing
1 Search (text box)   2 Cart (link)   3 Logitech M185 Wireless Mouse (link)
4 Add to cart (button)   5 Next page (button)
Just done: search "wireless mouse"
Said: put the first one in my basket and show me what's in it
```

It answers in short lines, about six word pieces each:

```
click 4
click 2
```

**The ten actions:**

| Action | What it reaches |
|---|---|
| `click N` | anything on the screen, also `click N twice`, `click N right` |
| `type TEXT`, `type TEXT in N` | any text box |
| `keys COMBO` | every shortcut, in every app: save, undo, copy, find, tabs, back, screenshot, lock |
| `scroll up`, `scroll down`, `scroll to WORDS` | what isn't visible yet |
| `open NAME` | an app, a folder, a file, a website, a page of the settings |
| `window minimize`, `maximize`, `restore`, `close`, with or without a name | windows |
| `set NAME VALUE` | volume, brightness, dark mode, Bluetooth and so on |
| `say TEXT` | an answer to a question |
| `ask QUESTION` | when it can't be known what is meant |
| `none` | words for another person |

### 3. Check, three questions only

1. **Is it possible?** Does the number exist, are the keys real keys, is there an app of that name? If not, the model is told so and answers once more.
2. **Can it be undone?** Sending, paying, deleting for good, signing out and shutting down ask you first. Everything else is simply done, and "undo" takes it back.
3. **Is the right window still in front?**

There is no check any more whether the model used your words. That check is what makes an app deaf to free language.

### 4. Do it: a ladder of ways

Every action goes down these steps until one works. That is what "somehow" means:

1. Tell the control directly to press itself. Fast, and it works behind other windows.
2. Click with the mouse at its place.
3. Use the keyboard: go to it and press Enter, or its shortcut.
4. Put numbers on the screen, and you say one.

### 5. Look

Compare the screen before and after. Three cases:

- **It changed:** next step, on the new list. Or done.
- **Nothing changed:** next step of the ladder.
- **Still nothing:** ask the model once more, with "this changed nothing". At most twice, then the numbers. It never ends with only "couldn't do that".

## The rules for the model

This is the whole prompt. The version I measured has the same rules and more action words. No app, no website and no sentence of yours is in it.

```
You turn what a person says into actions on their Windows PC.
They cannot use a mouse or keyboard. What you write is done as you write it.

You get the app in front, the other open windows, a numbered list of what is on the
screen, what was just done, and what they said.

Actions, one per line:
click N | type TEXT | type TEXT in N | keys COMBO | scroll up | scroll down |
scroll to WORDS | open NAME | window ACTION NAME | set NAME VALUE | say TEXT |
ask QUESTION | none

1. There is always a way. Work out what they want to be the case afterwards, whatever
   words they use, and bring it about.
2. The screen first: if something on the list does it, click it.
3. Otherwise the most direct way. Keys can do nearly everything in any app.
4. A complaint about something this PC controls is a request to put it right.
5. Several wishes: one after the other, in their order. Never add one they did not have.
6. Names and texts come from their words or from the screen. Never make one up.
7. Ask only if a wrong guess would do harm or nothing can be guessed.
8. None is only for words that are plainly meant for another person.

Write only the lines.
```

About ten fixed examples follow, one for each **kind** of action. They show the form of the answer and not phrases to copy. After training they can go.

## How it becomes good: training

The rules give speed and generality. Training gives the missing accuracy. It isn't hardcoding: the model learns how wishes and screens belong together, and then does so for sentences and apps it has never seen.

1. **About 10,000 examples:** screen, sentence, right lines. The others needed about that many. A big model writes the sentences, in every way people speak: short, polite, clumsy, with two wishes, with mistakes of the speech model.
2. **Real screens** from many apps, without private content. Never your recordings or messages, unless you say so.
3. **Every example is checked by a program:** does the number exist, are the keys valid?
4. **Remarks for other people** belong in it too, or it will do things you only talked about.
5. **Test on apps and sentences that are not in the training.** Otherwise the number is worth nothing.

A small addition to the model is trained (LoRA), not the whole model. That needs a rented graphics card or a strong PC, so it is a cost to decide on.

## Which model

| Model | For it | Against it |
|---|---|---|
| **Qwen3-4B int8, trained** (my choice) | runs on your PC, 0.28 s measured | sees no pictures |
| Qwen3.5-4B int4 | sees pictures, same size | slower in the measurements we have, download |
| [Qwen3.5-9B int4](https://huggingface.co/OpenVINO/Qwen3.5-9B-int4-ov) | a bit bigger, sees pictures, probably needs less training | expected to take about twice as long, not measured |

Pictures are only needed when a thing has no name, such as an icon. Then the numbers on the screen are quicker than any model of this size.

## Speed

| Part | Time |
|---|---|
| List of the screen | 0, it is ready |
| Short way | about 0.01 s, expected |
| Model | 0.28 s in the middle, 0.77 s for the slowest 5%, measured |
| Doing it | 0.01 to 0.1 s |
| Looking | up to 0.5 s, only before a next step |

**From your text to the first action: about 0.01 s the short way and about 0.3 s with the model.** The hearing comes before that and isn't touched.

Later: start the model while you still speak, and a tiny helper model that drafts the answer.

## What stays fixed

Being honest: a few things must stay fixed, and they are few.

1. The control words: stop, yes, no, undo, numbers.
2. The ten actions.
3. What can't be undone asks first. This must not depend on the model, because a model can be wrong. It needs one short list, for example send, pay, delete, sign out, shut down.
4. What is in password boxes is never read, shown or kept.
5. At most two new attempts, so that it never goes round in circles.

## What goes

All fixed phrases. All examples picked by the sentence. All knowledge about single apps and websites. The filter that decides which sentences the model may see. The second question "is this a request at all?". Guessing by spelling. Comparing names. The rule that a click must share a word with the sentence. And all repairs of single wrong answers.

## Risks

- **Room talk.** Without a filter the app hears everything as a wish. "None" has to be learned well, or you use the talk key. In my test "the kids turned the volume up and woke the baby" changed the volume.
- **Until the model is trained, it is worse than today:** 65% against 83%.
- **Trying again can do things twice.** So only steps that can be undone are tried again by themselves.
- **Learned phrases can be learned wrong.** One "undo" must remove them.

## How I would build it

| Step | What | Go on when |
|---|---|---|
| 1 | The numbered list, the ten actions, the ladder and the look, beside today's app and switched off | it works on 10 different apps |
| 2 | The rules and the ten examples | the first action comes in 0.3 s |
| 3 | The short way that learns | your most used sentences take it |
| 4 | The training examples, then the training | **at least 90% on sentences and apps it has never seen** |
| 5 | Both next to each other in your daily use | it is better than today's app for you |

Today's app stays until step 5 is passed. If you want only one thing from this design now, take the look and the ladder (steps 4 and 5 of the pipeline). They make every model better, today's too.
