# Smaller findings of the two reviewers, not checked yet

Read on 24 December 2026 at b4383a1. The larger ones are in `night-2-report.md`. Check each in the code before changing anything.

**Harm**
- After a new start of the engine, a change on the panel can give "scratch that" a wrong length, when two dictations have the same number (`DictatedText`, `TypeTextHandler.Fixed`).
- A gesture that was given up after 10 s is still done later, at its old place (`VisionLane.AnswerOf`, `VoiceSession` near 1432).
- Removing the app can leave a locked file with the user's words, and doesn't say so (`IRemoval.cs:102`, `Removal.cs:74`).
- "Delete all" and "Forget everything" can bring the old list back when its file was still being read (`ActivityList.cs:143`).
- A model file that is wrong for good is fetched again at every start (`Downloader.cs:217`).
- `make-setup.ps1 -Out X` deletes `X\app` without looking.
- Quitting while the models are being moved leaves them in the new folder without a list (`RealVoice.StopAsync`).

**What a user stumbles over**
- "What you can say" is longer than the screen and can't be scrolled by voice. It says "Click the cross", and not that "stop" closes it, too.
- "Models that you have added yourself stay" is not true for those from a folder (`CardViewModel.cs:168`).
- The card about a missing microphone promises "this PC's mic" also when there is none (`NoteCard.xaml.cs:20`).
- The cards "What's new", "Back on version" and "Version is ready" can only be closed with the mouse (`LiveApp.cs:167`).
- Without the speech model, set-up says that the microphone gives no sound, and that what is here works (`RealSetUp.cs:1048`, `:734`).
- "It goes on when X is connected" is forgotten when the engine starts again (`RealVoice.cs:835`).
- Two texts about updates contradict each other when "Update automatically" is off (`PageViewModels.cs:690`, `CardViewModel.cs:159`).
- The cross of the dictation panel turns its switch off for good and forgets the words, without saying so (`LiveSettings.cs:102`).
- "Pointing is on" is only shown while it is not listening, and offers "click this" there.
