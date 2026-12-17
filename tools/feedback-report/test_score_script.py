"""Tests for score_script.py: python -m unittest discover tools/feedback-report"""

import contextlib
import csv
import io
import json
import os
import tempfile
import unittest

import score_script as s

HERE = os.path.dirname(os.path.abspath(__file__))


def utterance(uid, heard, typed):
    """typed: [(text, [heard indices], doubt, conf)]"""
    return {
        "type": "feedback.utterance",
        "utterance_id": uid,
        "intent_id": uid,
        "heard": [{"w": w, "conf": 0.9, "is_last_word": False} for w in heard],
        "typed_text": " ".join(t[0] for t in typed),
        "typed": [{"text": t, "heard": h, "doubt": d, "conf": c, "is_last_word": False} for t, h, d, c in typed],
    }


SCRIPT = [
    {"id": "A1", "say": "", "expected": "Rahul will join the call at 7:45."},
    {"id": "A2", "say": "", "expected": "Call me on 9845007136."},
    {"id": "A3", "say": "", "expected": "Noted."},
]


class NormTests(unittest.TestCase):
    def test_case_and_punctuation_go_but_number_marks_stay(self):
        self.assertEqual(s.words("The flat costs ₹1,20,00,000."), ["the", "flat", "costs", "₹1,20,00,000"])
        self.assertEqual(s.words("At 7:45, 5% and 2.5 lakh."), ["at", "7:45", "5%", "and", "2.5", "lakh"])
        self.assertEqual(s.words("Let's go, now!"), ["lets", "go", "now"])

    def test_shared_cases(self):
        """score-cases.tsv: the C# ScriptWords tests read the same rows."""
        with open(os.path.join(HERE, "score-cases.tsv"), encoding="utf-8", newline="") as f:
            rows = list(csv.DictReader(f, delimiter="\t"))
        self.assertGreater(len(rows), 20)
        for row in rows:
            with self.subTest(a=row["a"], b=row["b"]):
                same = s.said(s.words(row["a"])) == s.said(s.words(row["b"]))
                self.assertEqual(same, row["same"] == "true", (s.said(s.words(row["a"])), s.said(s.words(row["b"]))))


class ScoreTests(unittest.TestCase):
    def score(self, *utterances):
        return s.score_session(SCRIPT, list(utterances))

    def test_hearing_and_formatting_errors_are_told_apart(self):
        lines = self.score(
            utterance(1, ["Rahu", "will", "join", "the", "call", "at", "quarter", "to", "eight."],
                      [("Rahu", [0], "none", 0.97), ("will", [1], "none", 1.0), ("join", [2], "none", 1.0), ("the", [3], "none", 1.0),
                       ("call", [4], "none", 1.0), ("at", [5], "none", 1.0), ("quarter", [6], "none", 1.0), ("to", [7], "none", 1.0),
                       ("eight.", [8], "none", 1.0)]),
            utterance(2, ["Call", "me", "on", "9845007136."],
                      [("Call", [0], "none", 1.0), ("me", [1], "none", 1.0), ("on", [2], "none", 1.0), ("9,845,007,136.", [3], "yellow", 0.6)]),
        )
        self.assertEqual([line.id for line in lines], ["A1", "A2"])
        errors = [(e.line, " ".join(e.expected), " ".join(w.text for w in e.typed), e.kind) for line in lines for e in line.errors]
        self.assertEqual(errors, [
            ("A1", "Rahul", "Rahu", "hearing"),
            ("A1", "7:45.", "quarter to eight.", "formatting"),
            ("A2", "9845007136.", "9,845,007,136.", "formatting"),
        ])
        t = s.totals(lines)
        self.assertEqual((t["lines"], t["words"], t["errors"], t["hearing"], t["formatting"], t["hearing_colored"]), (2, 11, 3, 1, 2, 0))

    def test_a_line_split_over_two_presses_is_found_and_a_missing_word_is_classified_from_what_was_heard(self):
        lines = self.score(
            utterance(1, ["Call", "me"], [("Call", [0], "none", 1.0), ("me", [1], "none", 1.0)]),
            utterance(2, ["on", "um", "9845007136."], [("on", [0], "none", 1.0), ("9845007136.", [2], "none", 1.0)]),
        )
        self.assertEqual([(line.id, line.errors) for line in lines], [("A2", [])])

    def test_a_word_heard_but_not_typed_is_formatting(self):
        lines = self.score(
            utterance(1, ["Call", "me", "on", "9845007136."], [("Call", [0], "none", 1.0), ("me", [1], "none", 1.0), ("9845007136.", [3], "none", 1.0)]),
        )
        self.assertEqual([(e.kind, e.expected) for e in lines[0].errors], [("formatting", ["on"])])

    def test_a_colored_misheard_word_is_counted(self):
        heard = ["Call", "me", "on", "9845007137."]
        lines = self.score(utterance(1, heard, [(w, [k], "red" if k == 3 else "none", 0.3) for k, w in enumerate(heard)]))
        self.assertEqual((s.totals(lines)["hearing"], s.totals(lines)["hearing_colored"]), (1, 1))

    def test_a_one_word_line_typed_wrong_is_not_found(self):
        self.assertEqual(self.score(utterance(1, ["Noded."], [("Noded.", [0], "red", 0.3)])), [])

    def test_lines_too_unlike_the_script_are_not_found(self):
        self.assertEqual(self.score(utterance(1, ["Hello", "there."], [("Hello", [0], "none", 1.0), ("there.", [1], "none", 1.0)])), [])

    def test_dictations_without_a_typed_map_are_unknown(self):
        u = utterance(1, ["Rahu"], [])
        u["typed"] = None
        u["typed_text"] = "Rahu will join the call at 7:45."
        lines = self.score(u)
        self.assertEqual([e.kind for e in lines[0].errors], ["unknown"])

    def test_the_script_file_has_25_part_a_lines(self):
        script = s.read_script(s.DEFAULT_SCRIPT)
        self.assertEqual([r["id"] for r in script], [f"A{k}" for k in range(1, 26)])


class CompareTests(unittest.TestCase):
    """Two runs of the same script: which errors went, which are new."""

    def line(self, uid, *words):
        return utterance(uid, list(words), [(w, [k], "none", 1.0) for k, w in enumerate(words)])

    def changes(self, before, after):
        changes, same = s.compare(s.score_session(SCRIPT, before), s.score_session(SCRIPT, after))
        return [(c.line, c.what, c.before, c.after) for c in changes], same

    def test_fixed_new_and_the_same(self):
        before = [self.line(1, "Rahu", "will", "join", "the", "call", "at", "7:45."), self.line(2, "Call", "me", "on", "9845007137.")]
        after = [self.line(1, "Rahul", "will", "join", "the", "coal", "at", "7:45."), self.line(2, "Call", "me", "on", "9845007137.")]
        self.assertEqual(self.changes(before, after), ([("A1", "fixed", "Rahu", "Rahul"), ("A1", "new", "call", "coal")], 1))

    def test_wrong_both_times_but_typed_differently(self):
        before = [self.line(1, "Rahu", "will", "join", "the", "call", "at", "7:45.")]
        after = [self.line(1, "Raoul", "will", "join", "the", "call", "at", "7:45.")]
        self.assertEqual(self.changes(before, after), ([("A1", "changed", "Rahu", "Raoul  (expected: Rahul)")], 0))

    def test_an_extra_word_that_goes_or_comes(self):
        clean = [self.line(1, "Rahul", "will", "join", "the", "call", "at", "7:45.")]
        extra = [self.line(1, "Rahul", "will", "join", "in", "the", "call", "at", "7:45.")]
        self.assertEqual(self.changes(extra, clean), ([("A1", "fixed", "in", "(gone)")], 0))
        self.assertEqual(self.changes(clean, extra), ([("A1", "new", "(nothing)", "in")], 0))

    def test_a_line_found_in_one_run_only(self):
        noted = [self.line(3, "Noted.")]
        self.assertEqual(self.changes(noted, []), ([("A3", "line lost", "Noted.", "(not found)")], 0))
        self.assertEqual(self.changes([], noted), ([("A3", "line found", "(not found)", "Noted.")], 0))

    def test_the_printed_comparison_ends_with_the_counts(self):
        changes, same = s.compare(s.score_session(SCRIPT, [self.line(1, "Rahu", "will", "join", "the", "call", "at", "7:45.")]),
                                  s.score_session(SCRIPT, [self.line(1, "Rahul", "will", "join", "the", "call", "at", "7:45.")]))
        self.assertEqual(s.change_lines(changes, same)[-1], "  1 fixed; 0 error(s) the same in both")
        self.assertEqual(s.change_lines([], 2), ["  nothing changed (2 error(s) the same in both)"])

    def new_errors(self, unboosted, *after):
        line = self.line(1, *after)
        line["unboosted_text"] = unboosted
        clean = [self.line(1, "Rahul", "will", "join", "the", "call", "at", "7:45.")]
        changes, _ = s.compare(s.score_session(SCRIPT, clean), s.score_session(SCRIPT, [line]))
        return [(c.after, c.unboosted_right) for c in changes if c.what == "new"], s.change_lines(changes, 0)

    def test_a_new_error_the_decode_without_hotwords_did_not_make(self):
        new, printed = self.new_errors("Rahul will join the call at quarter to eight.", "Rahul", "will", "join", "the", "crore", "at", "7:45.")
        self.assertEqual(new, [("crore", True)])
        self.assertEqual(printed[0].split("->")[1], " crore  (right without hotwords)")
        self.assertEqual(printed[-1], "  1 new (1 of them right in the same audio without hotwords); 0 error(s) the same in both")

    def test_a_new_error_both_decodes_made(self):
        new, printed = self.new_errors("Rahul will join the core at 7:45.", "Rahul", "will", "join", "the", "core", "at", "7:45.")
        self.assertEqual(new, [("core", False)])
        self.assertEqual(printed[-1], "  1 new; 0 error(s) the same in both")

    def test_new_errors_with_a_missing_or_an_extra_word(self):
        heard = "Rahul will join the call at 7:45."
        self.assertEqual(self.new_errors(heard, "Rahul", "will", "join", "the", "at", "7:45.")[0], [("(nothing)", True)])
        self.assertEqual(self.new_errors(heard, "Rahul", "will", "join", "in", "the", "call", "at", "7:45.")[0], [("in", True)])
        self.assertEqual(self.new_errors(None, "Rahul", "will", "join", "in", "the", "call", "at", "7:45.")[0], [("in", False)])  # no second decode

    def test_comparing_two_session_files(self):
        def run(folder, name, extra, *words):
            path = os.path.join(folder, name)
            session = {"type": "feedback.session", "session": name, **({} if extra is None else {"extra_hotwords": extra})}
            with open(path, "w", encoding="utf-8") as f:
                f.write("\n".join(json.dumps(r) for r in (session, self.line(1, *words))))
            return path

        with tempfile.TemporaryDirectory() as folder:
            a = run(folder, "a.jsonl", False, "Rahu", "will", "join", "the", "call", "at", "7:45.")
            b = run(folder, "b.jsonl", True, "Rahul", "will", "join", "the", "call", "at", "7:45.")
            old = run(folder, "old.jsonl", None, "Rahul", "will", "join", "the", "call", "at", "7:45.")
            out = s.compare_runs(SCRIPT, a, b, 1)
            self.assertEqual(out[0], "a: a.jsonl (without extra hotwords)")
            self.assertEqual(out[2], "b: b.jsonl (with extra hotwords)")
            self.assertIn("1 error(s): 1 hearing", out[1])
            self.assertIn("0 error(s)", out[3])
            self.assertEqual(out[-1], "  1 fixed; 0 error(s) the same in both")
            self.assertIn("not recorded", s.compare_runs(SCRIPT, old, b, 1)[0])
            with contextlib.redirect_stdout(io.StringIO()) as printed:
                self.assertIsNone(s.compare_runs(SCRIPT, a, b, 10))
            self.assertIn("not a run of the script", printed.getvalue())


if __name__ == "__main__":
    unittest.main()
