#!/usr/bin/env python3
"""Feedback experiment 1, step 6 (15 Dec 2026): re-score feedback sessions at other thresholds.

Reads the session logs Assistant.Voice --feedback writes (demo/output/feedback/<session>.jsonl:
feedback.session, feedback.utterance and feedback.action records) and asks, for red thresholds
0.10-0.50 and yellow thresholds 0.30-0.80 in 0.05 steps: how many typed words would have been
coloured, and how many of the words the tester corrected would have been caught.

A word counts as corrected when the tester deleted it, replaced it, or marked it wrong and did not
later mark it right (the console's ":report" counts the same way). A word cleared with others in
one edit (a select-all delete, a sent chat message) is not: logs from before "cleared" existed
have those as "deleted", so deletions logged at the same moment for two or more dictations are
read as cleared too. A word the decode without
hotwords heard differently was raised to at least yellow when it was logged; it stays at least
yellow at every threshold here.

Round 2 (15 Dec 2026): a dictation logged would_drop (normal mode would have held it back or dropped
it as noise; --feedback typed it) is counted in the grid, and counted again without: the *_kept
columns, and the "without them" line.

Round 3 (17 Dec 2026): the words of an address bar or search box that Enter or a website used up are cleared, not
corrected, and so is a word a long dictation was typed over while it was still selected from the panel
(overwritten). Logs from before that have them as "replaced" and "deleted"; they are recognised here by what
stands there afterwards: the empty address bar's own name ("Address and search bar"), a web address, or the next
dictation.

Usage:
    python tools/feedback-report/feedback_report.py                     # every session in demo/output/feedback
    python tools/feedback-report/feedback_report.py a.jsonl b.jsonl     # these sessions
    python tools/feedback-report/feedback_report.py --csv grid.csv      # the grid as CSV too

Standard library only. Nothing is sent anywhere.
"""

import argparse
import csv
import glob
import json
import os
import re
import sys

REDS = [round(0.10 + 0.05 * i, 2) for i in range(9)]  # 0.10 .. 0.50
YELLOWS = [round(0.30 + 0.05 * i, 2) for i in range(11)]  # 0.30 .. 0.80
WIPE_MS = 5  # deletions logged within this many ms of each other came from one edit
SAME_GO_MS = 1500  # changes reported this close together were one go (the tracker's 1.2 s to settle, and one reading)
CORRECTION_MAX_WORDS = 3  # DocumentTracker.CorrectionMaxWords
EMPTY_ADDRESS_BAR = "Address and search bar"  # what Chrome's and Edge's address bar reads as when it is empty
BROWSERS = {"chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe"}
# As FieldText.IsWebAddress (src/Assistant.Understand/Feedback/FieldText.cs).
WEB_ADDRESS = re.compile(r"^(?:[a-z][a-z0-9+.\-]*://\S+|[a-z]:/\S+|(?:localhost|\d{1,3}(?:\.\d{1,3}){3}|[a-z0-9\-]+(?:\.[a-z0-9\-]+)*\.[a-z]{2,})"
                         r"(?::\d+)?(?:[/?#]\S*)?)$", re.IGNORECASE)
DEFAULT_DIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "demo", "output", "feedback")


def level(conf, red, yellow):
    """The doubt level of a confidence at these thresholds (as WordDoubt.Level)."""
    if conf is None:
        return "none"
    if conf < red:
        return "red"
    if conf < yellow:
        return "yellow"
    return "none"


class Session:
    """One session's typed words and what the tester did to them."""

    def __init__(self, path):
        self.path = path
        self.red_below = 0.30
        self.yellow_below = 0.60
        self.dictations = 0
        self.words = {}  # (utterance_id, intent_id, index) -> word
        self.would_drop = set()  # keys of words whose dictation normal mode would have held back or dropped
        self.would_drop_dictations = 0
        self.would_drop_noise = 0
        changed = set()
        marks = {}
        cleared = set()
        overwritten = set()
        deletions = []  # (t_ms, key) of deletions found in the document, to find old logs' wipes
        records = []
        with open(path, encoding="utf-8") as lines:
            for number, line in enumerate(lines, 1):
                line = line.strip()
                if not line:
                    continue
                try:
                    record = json.loads(line)
                except json.JSONDecodeError as e:
                    raise SystemExit(f"{path}:{number}: not JSON ({e})")
                records.append(record)
        used_up, typed_over = before_round_3(records)
        for at, record in enumerate(records):
            kind = record.get("type")
            if kind == "feedback.session" and record.get("event") == "start":
                self.red_below = record["red_below"]
                self.yellow_below = record["yellow_below"]
            elif kind == "feedback.utterance":
                self.dictations += 1
                junk = bool(record.get("would_drop"))
                self.would_drop_dictations += junk
                self.would_drop_noise += junk and record.get("would_drop_reason") == "noise"
                for index, word in enumerate(record.get("typed") or []):
                    key = (record["utterance_id"], record["intent_id"], index)
                    self.words[key] = word
                    if junk:
                        self.would_drop.add(key)
            elif kind == "feedback.action":
                key = (record["utterance_id"], record["intent_id"], record["word_index"])
                if at in used_up:
                    cleared.add(key)
                elif at in typed_over:
                    overwritten.add(key)
                elif record["action"] == "deleted" and record.get("how") == "edit" and record.get("t_ms") is not None:
                    deletions.append((record["t_ms"], key))
                elif record["action"] == "replaced" and only_punctuation(record.get("before"), record.get("after")):
                    pass  # "Rahul." made "Rahul": no word was wrong
                elif record["action"] in ("deleted", "replaced", "replaced_by_dictation"):
                    changed.add(key)
                elif record["action"] == "overwritten":
                    overwritten.add(key)
                elif record["action"] == "cleared":
                    cleared.add(key)
                    # Cleared after deleted: the rest of a one-line field went in the same go, so it was no correction.
                    deletions = [d for d in deletions if d[1] != key]
                elif record["action"] == "marked_wrong":
                    marks[key] = True
                elif record["action"] == "marked_right":
                    marks[key] = False
        for group in moments(deletions):
            utterances = {(key[0], key[1]) for _, key in group}
            (cleared if len(utterances) >= 2 else changed).update(key for _, key in group)
        wrong = {k for k, v in marks.items() if v}
        self.corrected = {k for k in changed | wrong if k in self.words}
        self.cleared = {k for k in cleared if k in self.words and k not in self.corrected}
        self.overwritten = {k for k in overwritten if k in self.words and k not in self.corrected}

    def raised(self, word):
        """Logged as yellow though its confidence was not: the decode without hotwords disagreed."""
        return word["doubt"] == "yellow" and level(word["conf"], self.red_below, self.yellow_below) == "none"

    def doubt(self, word, red, yellow):
        found = level(word["conf"], red, yellow)
        return "yellow" if found == "none" and self.raised(word) else found


def only_punctuation(before, after):
    """The two differ only in punctuation around the word (SaidWord.OnlyPunctuation in the console)."""
    def core(text):
        return (text or "").strip().lstrip("\"'([{“‘").rstrip(".,;:!?…\"')]}”’")
    return before != after and core(before) != "" and core(before) == core(after)


def before_round_3(records):
    """
    In a log from before round 3 (its actions have no by_utterance_id): the places of the actions that were an address
    bar used up, and of those that were a later dictation typed over a word still selected from the panel.
    """
    apps, texts = {}, []
    for at, r in enumerate(records):
        if r.get("type") == "feedback.utterance":
            apps[r["utterance_id"]] = ((r.get("app") or {}).get("process") or "").lower()
            texts.append((at, r.get("typed_text") or ""))
    acts = [(at, r) for at, r in enumerate(records) if r.get("type") == "feedback.action" and "by_utterance_id" not in r and r.get("how") == "edit"]
    used_up, typed_over, gone = set(), set(), {}
    for at, r in acts:
        after = (r.get("after") or "").strip()
        if r["action"] not in ("replaced", "cleared") or not after or apps.get(r["utterance_id"]) not in BROWSERS:
            continue
        if after != EMPTY_ADDRESS_BAR and not WEB_ADDRESS.match(after):
            continue
        # The field was used up here: this word, and the words reported gone just before it, one after another.
        since = r["t_ms"]
        for before, d in reversed([a for a in acts if a[0] <= at or a[1]["t_ms"] - r["t_ms"] <= WIPE_MS]):
            if d["action"] == "deleted" and apps.get(d["utterance_id"]) in BROWSERS and since - d["t_ms"] <= SAME_GO_MS:
                used_up.add(before)
                since = min(since, d["t_ms"])
        used_up.add(at)
        gone.setdefault((r["utterance_id"], r["intent_id"], r["word_index"]), at)
    selected = set()
    for at, r in enumerate(records):
        if r.get("type") != "feedback.action" or "by_utterance_id" in r:
            continue
        key = (r["utterance_id"], r["intent_id"], r["word_index"])
        if key in gone and at > gone[key]:
            used_up.add(at)  # whatever was in the address bar later was not this word any more
        if r["action"] == "selected":
            selected = {key}
        elif r["action"] == "replaced" and key in selected and len((r.get("after") or "").split()) > CORRECTION_MAX_WORDS:
            if any(place > at and text.startswith(r["after"]) for place, text in texts):
                typed_over.add(at)
    return used_up, typed_over


def moments(deletions):
    """Deletions grouped by when they were logged: one group per edit."""
    groups = []
    for t, key in sorted(deletions, key=lambda d: d[0]):
        if groups and t - groups[-1][-1][0] <= WIPE_MS:
            groups[-1].append((t, key))
        else:
            groups.append([(t, key)])
    return groups


def score(sessions, red, yellow):
    """The numbers for one pair of thresholds over every session."""
    row = {"red": red, "yellow": yellow, "words": 0, "red_words": 0, "yellow_words": 0, "corrected": 0,
           "caught": 0, "caught_red": 0, "last_corrected": 0,
           "words_kept": 0, "coloured_kept": 0, "corrected_kept": 0, "caught_kept": 0}
    for s in sessions:
        for key, word in s.words.items():
            d = s.doubt(word, red, yellow)
            kept = key not in s.would_drop
            row["words"] += 1
            row["red_words"] += d == "red"
            row["yellow_words"] += d == "yellow"
            row["words_kept"] += kept
            row["coloured_kept"] += kept and d != "none"
            if key in s.corrected:
                row["corrected"] += 1
                row["caught"] += d != "none"
                row["caught_red"] += d == "red"
                row["last_corrected"] += bool(word.get("is_last_word"))
                row["corrected_kept"] += kept
                row["caught_kept"] += kept and d != "none"
    coloured = row["red_words"] + row["yellow_words"]
    row["coloured"] = coloured
    row["coloured_pct"] = pct(coloured, row["words"])
    row["caught_pct"] = pct(row["caught"], row["corrected"])
    row["precision_pct"] = pct(row["caught"], coloured)
    row["red_precision_pct"] = pct(row["caught_red"], row["red_words"])
    return row


def pct(part, whole):
    return None if whole == 0 else round(100.0 * part / whole, 1)


def show(value):
    return "-" if value is None else f"{value:.0f}%"


def grid(sessions):
    return [score(sessions, r, y) for r in REDS for y in YELLOWS if r <= y]


def main(argv=None):
    parser = argparse.ArgumentParser(description="Re-score feedback sessions at other red and yellow thresholds.")
    parser.add_argument("sessions", nargs="*", help="session .jsonl files (default: every one in demo/output/feedback)")
    parser.add_argument("--csv", help="also write the grid to this CSV file")
    args = parser.parse_args(argv)

    paths = args.sessions or sorted(glob.glob(os.path.join(DEFAULT_DIR, "*.jsonl")))
    if not paths:
        print(f"No sessions: none given and none in {os.path.normpath(DEFAULT_DIR)}.", file=sys.stderr)
        return 1
    sessions = [Session(p) for p in paths]
    rows = grid(sessions)

    words = sum(len(s.words) for s in sessions)
    corrected = sum(len(s.corrected) for s in sessions)
    logged = {(s.red_below, s.yellow_below) for s in sessions}
    cleared = sum(len(s.cleared) for s in sessions)
    overwritten = sum(len(s.overwritten) for s in sessions)
    print(f"{len(sessions)} session(s), {sum(s.dictations for s in sessions)} dictation(s), {words} typed word(s), {corrected} corrected"
          + (f", {cleared} cleared with others in one edit or with an address bar used (not counted)" if cleared else "")
          + (f", {overwritten} overwritten by a later dictation (not counted)" if overwritten else ""))
    junk = sum(s.would_drop_dictations for s in sessions)
    if junk:
        noise = sum(s.would_drop_noise for s in sessions)
        print(f"would drop: {junk} dictation(s), {sum(len(s.would_drop) for s in sessions)} word(s) normal mode would hold back "
              f"or drop (noise {noise}, unsure {junk - noise}): counted in the grid; *_kept columns leave them out")
        for red, yellow in sorted(logged):
            r = score(sessions, red, yellow)
            print(f"  without them, at red {red:.2f} / yellow {yellow:.2f}: {r['words_kept']} typed word(s), {r['coloured_kept']} coloured, "
                  f"corrected {r['corrected_kept']}, caught {r['caught_kept']} ({show(pct(r['caught_kept'], r['corrected_kept']))})")
    print("caught: corrected words that would be red or yellow; precision: coloured words the tester corrected")
    print("* the thresholds a session was logged with\n")
    print(f"{'red':>5} {'yellow':>6}  {'coloured':>12}  {'caught':>12}  {'precision':>9}  {'red precision':>13}")
    for row in rows:
        mark = "*" if (row["red"], row["yellow"]) in logged else " "
        print(f"{row['red']:5.2f} {row['yellow']:6.2f}{mark} {row['coloured']:5d} {show(row['coloured_pct']):>6}  "
              f"{row['caught']:5d} {show(row['caught_pct']):>6}  {show(row['precision_pct']):>9}  {show(row['red_precision_pct']):>13}")
    if corrected:
        last = rows[0]["last_corrected"]
        print(f"\nlast word heard: {last} of {corrected} corrected word(s) ({show(pct(last, corrected))})")

    if args.csv:
        with open(args.csv, "w", newline="", encoding="utf-8") as out:
            writer = csv.DictWriter(out, fieldnames=list(rows[0].keys()))
            writer.writeheader()
            writer.writerows(rows)
        print(f"\nwrote {args.csv}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
