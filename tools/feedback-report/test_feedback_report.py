"""Tests for feedback_report.py: python -m unittest discover tools/feedback-report"""

import contextlib
import io
import json
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import feedback_report as fr  # noqa: E402


def word(text, conf, doubt, last=False):
    return {"text": text, "heard": [0], "conf": conf, "doubt": doubt, "is_last_word": last}


def utterance(uid, typed):
    return {"type": "feedback.utterance", "v": 1, "utterance_id": uid, "intent_id": uid, "typed": typed}


def action(uid, index, kind, how="panel"):
    return {"type": "feedback.action", "v": 1, "utterance_id": uid, "intent_id": uid, "word_index": index, "action": kind, "how": how}


SESSION = [
    {"type": "feedback.session", "v": 1, "event": "start", "red_below": 0.30, "yellow_below": 0.60},
    utterance(1, [word("Call", 0.95, "none"), word("Rahl", 0.21, "red"), word("on", 0.9, "none"), word("Friday.", 0.48, "yellow", last=True)]),
    # "word" heard as "world" without hotwords: logged yellow at 0.92.
    utterance(2, [word("open", 0.95, "none"), word("word", 0.92, "yellow"), word("now", 0.7, "none", last=True)]),
    action(1, 1, "replaced", "edit"),       # Rahl -> Rahul: corrected, red
    action(1, 3, "marked_wrong"),           # Friday. marked wrong ...
    action(1, 3, "marked_right"),           # ... then right: not corrected
    action(2, 2, "deleted"),                # now: corrected, not coloured (0.70), last word
    action(2, 0, "selected"),               # selecting corrects nothing
    {"type": "feedback.session", "v": 1, "event": "end", "red_below": 0.30, "yellow_below": 0.60},
]


class FeedbackReportTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.dir.name, "s.jsonl")
        with open(self.path, "w", encoding="utf-8") as f:
            for record in SESSION:
                f.write(json.dumps(record) + "\n")
        self.session = fr.Session(self.path)

    def tearDown(self):
        self.dir.cleanup()

    def test_levels_match_the_console(self):
        self.assertEqual(fr.level(0.29, 0.30, 0.60), "red")
        self.assertEqual(fr.level(0.30, 0.30, 0.60), "yellow")
        self.assertEqual(fr.level(0.60, 0.30, 0.60), "none")
        self.assertEqual(fr.level(None, 0.30, 0.60), "none")

    def test_corrected_words_are_deleted_replaced_or_still_marked_wrong(self):
        self.assertEqual(self.session.corrected, {(1, 1, 1), (2, 2, 2)})

    def test_an_edit_that_changes_only_punctuation_is_not_a_correction(self):
        self.assertTrue(fr.only_punctuation("Rahul.", "Rahul"))
        for before, after in (("Candy.", "canteen"), ("its", "it's"), ("5%", "5"), ("Rahul", "Rahul"), ("Rahul.", None), (".", ",")):
            self.assertFalse(fr.only_punctuation(before, after), (before, after))
        path = os.path.join(self.dir.name, "p.jsonl")
        with open(path, "w", encoding="utf-8") as f:
            for record in SESSION[:3] + [dict(action(1, 3, "replaced", "edit"), before="Friday.", after="Friday"), dict(action(1, 1, "replaced", "edit"), before="Rahl", after="Rahul")]:
                f.write(json.dumps(record) + "\n")
        self.assertEqual(fr.Session(path).corrected, {(1, 1, 1)})

    def test_at_the_logged_thresholds_the_numbers_are_the_consoles(self):
        row = fr.score([self.session], 0.30, 0.60)
        self.assertEqual((row["words"], row["red_words"], row["yellow_words"]), (7, 1, 2))
        self.assertEqual((row["corrected"], row["caught"], row["caught_red"], row["last_corrected"]), (2, 1, 1, 1))
        self.assertEqual(row["caught_pct"], 50.0)

    def test_higher_yellow_catches_more_and_a_disagreement_stays_yellow(self):
        row = fr.score([self.session], 0.30, 0.75)
        self.assertEqual(row["caught"], 2)  # "now" at 0.70 is yellow now
        self.assertEqual(self.session.doubt(self.session.words[(2, 2, 1)], 0.10, 0.30), "yellow")  # "word", raised

    def test_the_grid_covers_the_steps_with_red_never_above_yellow(self):
        rows = fr.grid([self.session])
        self.assertEqual(fr.REDS[0], 0.10)
        self.assertEqual(fr.REDS[-1], 0.50)
        self.assertEqual(fr.YELLOWS[-1], 0.80)
        self.assertTrue(all(r["red"] <= r["yellow"] for r in rows))
        self.assertEqual(len(rows), sum(1 for r in fr.REDS for y in fr.YELLOWS if r <= y))

    def test_the_command_line_prints_and_writes_csv(self):
        out = os.path.join(self.dir.name, "grid.csv")
        self.assertEqual(fr.main([self.path, "--csv", out]), 0)
        with open(out, encoding="utf-8") as f:
            self.assertTrue(f.readline().startswith("red,yellow,words"))


def edit_at(uid, index, kind, t_ms):
    return dict(action(uid, index, kind, "edit"), t_ms=t_ms)


class WipeTests(unittest.TestCase):
    """15 Dec 2026 live runs: a select-all delete was logged as 21 corrections."""

    def session(self, actions):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        path = os.path.join(d.name, "w.jsonl")
        records = [SESSION[0], SESSION[1], SESSION[2]] + actions
        with open(path, "w", encoding="utf-8") as f:
            for record in records:
                f.write(json.dumps(record) + "\n")
        return fr.Session(path)

    def test_cleared_words_are_not_corrected(self):
        s = self.session([edit_at(1, 0, "cleared", 900), edit_at(2, 1, "cleared", 900), edit_at(1, 1, "replaced", 500)])
        self.assertEqual(s.corrected, {(1, 1, 1)})
        self.assertEqual(s.cleared, {(1, 1, 0), (2, 2, 1)})
        self.assertEqual(fr.score([s], 0.30, 0.60)["corrected"], 1)

    def test_old_logs_deletions_of_two_dictations_at_one_moment_were_a_wipe(self):
        s = self.session([edit_at(1, 0, "deleted", 4000), edit_at(1, 1, "deleted", 4001), edit_at(2, 0, "deleted", 4002),
                          edit_at(2, 2, "deleted", 2000)])  # "now" deleted alone, earlier: a correction
        self.assertEqual(s.cleared, {(1, 1, 0), (1, 1, 1), (2, 2, 0)})
        self.assertEqual(s.corrected, {(2, 2, 2)})

    def test_one_dictation_deleted_at_once_is_still_a_correction(self):
        s = self.session([edit_at(1, 0, "deleted", 4000), edit_at(1, 1, "deleted", 4000), edit_at(1, 2, "deleted", 4001)])
        self.assertEqual(s.corrected, {(1, 1, 0), (1, 1, 1), (1, 1, 2)})
        self.assertEqual(s.cleared, set())


class WouldDropTests(unittest.TestCase):
    """Round 2, step 2: the same session as FeedbackReportTests.Dictation_normal_mode_would_drop_is_counted_with_and_without."""

    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.path = os.path.join(d.name, "j.jsonl")
        junk = dict(utterance(3, [word("Mm-hmm.", 0.12, "red", last=True)]), would_drop=True, would_drop_reason="noise")
        records = SESSION[:-1] + [junk, action(3, 0, "deleted"), SESSION[-1]]
        with open(self.path, "w", encoding="utf-8") as f:
            for record in records:
                f.write(json.dumps(record) + "\n")
        self.session = fr.Session(self.path)

    def test_counted_with_and_without(self):
        row = fr.score([self.session], 0.30, 0.60)
        self.assertEqual((row["words"], row["red_words"], row["yellow_words"], row["corrected"], row["caught"]), (8, 2, 2, 3, 2))
        self.assertEqual((row["words_kept"], row["coloured_kept"], row["corrected_kept"], row["caught_kept"]), (7, 3, 2, 1))
        self.assertEqual((self.session.would_drop_dictations, len(self.session.would_drop), self.session.would_drop_noise), (1, 1, 1))

    def test_the_command_line_says_so(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            fr.main([self.path])
        text = out.getvalue()
        self.assertIn("would drop: 1 dictation(s), 1 word(s) normal mode would hold back or drop (noise 1, unsure 0)", text)
        self.assertIn("without them, at red 0.30 / yellow 0.60: 7 typed word(s), 3 coloured, corrected 2, caught 1 (50%)", text)

    def test_logs_without_would_drop_count_every_word_as_kept(self):
        path = self.path.replace("j.jsonl", "old.jsonl")
        with open(path, "w", encoding="utf-8") as f:
            for record in SESSION:
                f.write(json.dumps(record) + "\n")
        row = fr.score([fr.Session(path)], 0.30, 0.60)
        self.assertEqual((row["words_kept"], row["corrected_kept"]), (row["words"], row["corrected"]))
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            fr.main([path])
        self.assertNotIn("would drop", out.getvalue())


class UsedUpTests(unittest.TestCase):
    """Round 3, step 1: an address bar used up, and a dictation typed over a word the panel had selected."""

    def session(self, *records):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "s.jsonl")
            with open(path, "w", encoding="utf-8") as f:
                for record in records:
                    f.write(json.dumps(record) + "\n")
            return fr.Session(path)

    @staticmethod
    def said(uid, text, app="chrome.exe"):
        return {**utterance(uid, [word(t, 0.9, "none") for t in text.split()]), "app": {"process": app, "name": app}, "typed_text": text}

    @staticmethod
    def did(t_ms, uid, index, kind, before, after=None, how="edit", **more):
        return {**action(uid, index, kind, how), "t_ms": t_ms, "before": before, "after": after, **more}

    def test_old_logs_address_bar_emptied_word_by_word(self):
        # 20261215-181113-1536, utterances 4, 12 and 17.
        s = self.session(
            self.said(4, "Okay, but that was."),
            self.did(62626, 4, 2, "deleted", "that"), self.did(62635, 4, 3, "deleted", "was."),
            self.did(63225, 4, 0, "replaced", "Okay,", "Address and search bar"), self.did(63225, 4, 1, "deleted", "but"),
            self.said(12, "Yes."), self.did(93529, 12, 0, "replaced", "Yes.", "Address and search bar"),
            self.did(100014, 12, 0, "replaced", "Address and search bar", "10."), self.did(108226, 12, 0, "replaced", "10.", "10.162."),
            self.said(17, "I tap in the clear."),
            self.did(113930, 17, 4, "deleted", "clear."), self.did(114838, 17, 2, "deleted", "in"), self.did(114838, 17, 3, "deleted", "the"),
            self.did(115145, 12, 0, "cleared", "10.162.", "Address and search bar"), self.did(115145, 17, 0, "cleared", "I"),
            self.did(115145, 17, 1, "cleared", "tap"))
        self.assertEqual(s.corrected, set())
        self.assertEqual(len(s.cleared), 10)

    def test_old_logs_going_to_a_website(self):
        # 20261215-193759-b1d0, utterance 22.
        s = self.session(self.said(22, "I am open"), self.did(135717, 22, 0, "replaced", "I", "claude.ai/chat/c2001171"),
                         self.did(135717, 22, 1, "deleted", "am"), self.did(135718, 22, 2, "deleted", "open"))
        self.assertEqual((s.corrected, len(s.cleared)), (set(), 3))

    def test_a_correction_earlier_or_in_another_app_stays(self):
        s = self.session(self.said(1, "I am open"), self.said(2, "see example.com", app="Notepad.exe"),
                         self.did(1000, 1, 1, "deleted", "am"), self.did(9000, 1, 0, "replaced", "I", "Address and search bar"),
                         self.did(9000, 2, 1, "replaced", "example.com", "example.org"))
        self.assertEqual(s.corrected, {(1, 1, 1), (2, 2, 1)})

    def test_old_logs_the_next_dictation_typed_over_the_selected_word(self):
        # 20261217-155507-f6b9, utterance 4: the tracker saw the next dictation half typed.
        s = self.session(self.said(4, "The Review meet is on the 14th of December.", "WINWORD.EXE"),
                         self.did(38347, 4, 6, "selected", "14th", how="panel"),
                         self.did(48623, 4, 6, "replaced", "14th", "Yes, so here the model"),
                         self.said(5, "Yes, so here the model says that okay", "WINWORD.EXE"))
        self.assertEqual((s.corrected, s.overwritten), (set(), {(4, 4, 6)}))

    def test_new_logs_say_it_themselves(self):
        s = self.session(self.said(1, "call Rahl now in Pune"), self.said(2, "Rahul"),
                         self.did(2000, 1, 1, "replaced_by_dictation", "Rahl", "Rahul", how="panel", by_utterance_id=2),
                         self.did(3000, 1, 2, "overwritten", "now", "and then we went on", how="panel", by_utterance_id=3),
                         self.did(4000, 1, 3, "deleted", "in", by_utterance_id=None), self.did(4600, 1, 3, "cleared", "in", by_utterance_id=None),
                         self.did(5000, 1, 4, "replaced", "Pune", "example.com", by_utterance_id=None))
        self.assertEqual((s.corrected, s.overwritten, s.cleared), ({(1, 1, 1), (1, 1, 4)}, {(1, 1, 2)}, {(1, 1, 3)}))


if __name__ == "__main__":
    unittest.main()
