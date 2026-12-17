#!/usr/bin/env python3
"""Feedback experiment, round 2, step 1 (15 Dec 2026): score dictated script lines against the known answer.

Reads demo/feedback-script-v2.tsv (Part A: id, say, expected) and the session logs Assistant.Voice --feedback
writes (demo/output/feedback/<session>.jsonl). For each session, every script line is looked for in the typed
words (all dictations in order, so a line split over two presses is still found), lined up with the expected
words word by word, and every difference is listed: the line, the expected and the typed words, and each typed
word's color and confidence. Words are compared without case or punctuation, except that the rupee sign, ":",
"%" and the commas and decimal point inside a number are kept.

Each error is marked, where the log can tell:
  hearing     the words Parakeet heard were already wrong ("Rahu" for Rahul, "1,290" for 1,29,990)
  formatting  the heard words were right and Block 7 typed them wrong ("9845007136" typed "9,845,007,136")
  unknown     no typed-word map for that dictation
Heard and expected words are compared by what they say, so "1 crore 20 lakh" and "1,20,00,000" are the same,
as are "half past ten" and "10:30", or "Doctor" and "Dr.".

A line counts as dictated when at least 70% of its words are found in order. A session is scored when at least 10
of the script's lines are found (--min-lines): sessions from before script v2 read an older script, and its lines
that are only similar ("the project budget is five lakh rupees") would show up as errors.

The console's "report" prints the same totals (Assistant.Understand/Feedback/ScriptScore.cs, the same rules).

Usage:
    python tools/feedback-report/score_script.py                  # every session in demo/output/feedback
    python tools/feedback-report/score_script.py a.jsonl          # these sessions
    python tools/feedback-report/score_script.py --script other.tsv

After a Block 7 change, --replay-text sends the words heard in each session through Block 7 as it is now (with
Assistant.Voice --replay-text; nothing is typed and no microphone is used), scores the result, and lists what
changed against what was typed then. Words heard wrong stay wrong.
    python tools/feedback-report/score_script.py --replay-text demo/output/feedback/20261215-170734-eae8.jsonl

--compare takes two runs of the script, such as one without and one with --extra-hotwords, and prints line by line
which errors were fixed, which are new, and the totals. The new ones are the cases to watch: where the second
run's log also has the decode without hotwords and that one was right, the line says so, because then the hotwords
did the harm and not the way the line was said.
    python tools/feedback-report/score_script.py --compare without.jsonl with.jsonl

Standard library only. Nothing is sent anywhere.
"""

import argparse
import csv
import glob
import json
import math
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", ".."))
DEFAULT_SCRIPT = os.path.join(ROOT, "demo", "feedback-script-v2.tsv")
DEFAULT_DIR = os.path.join(ROOT, "demo", "output", "feedback")
REPLAY_DIR = os.path.join(ROOT, "demo", "output", "feedback-replay")  # not DEFAULT_DIR: a replay is not a session
FOUND_AT = 0.7  # share of a line's words that must be found, in order
MIN_LINES = 10  # lines a session needs to be scored as a run of this script

# ---- words ---------------------------------------------------------------------------------------------------


def norm(word):
    """A word as compared: lower case, no punctuation, but ₹, % and the , . : inside a number kept."""
    w = word.lower().replace("’", "").replace("'", "")
    out = []
    for i, c in enumerate(w):
        if c.isalnum() or c in "₹%":
            out.append(c)
        elif c in ".,:" and 0 < i < len(w) - 1 and w[i - 1].isdigit() and w[i + 1].isdigit():
            out.append(c)
    return "".join(out)


def words(text):
    return [n for n in (norm(w) for w in text.split()) if n]


UNITS = {"zero": 0, "one": 1, "two": 2, "three": 3, "four": 4, "five": 5, "six": 6, "seven": 7, "eight": 8, "nine": 9}
TEENS = {"ten": 10, "eleven": 11, "twelve": 12, "thirteen": 13, "fourteen": 14, "fifteen": 15, "sixteen": 16,
         "seventeen": 17, "eighteen": 18, "nineteen": 19}
TENS = {"twenty": 20, "thirty": 30, "forty": 40, "fifty": 50, "sixty": 60, "seventy": 70, "eighty": 80, "ninety": 90}
SCALES = {"hundred": 100, "thousand": 1000, "lakh": 100000, "lakhs": 100000, "crore": 10000000, "crores": 10000000,
          "million": 1000000, "billion": 1000000000}
ORDINALS = {"first": 1, "second": 2, "third": 3, "fourth": 4, "fifth": 5, "sixth": 6, "seventh": 7, "eighth": 8,
            "ninth": 9, "tenth": 10, "eleventh": 11, "twelfth": 12, "thirteenth": 13, "fourteenth": 14,
            "fifteenth": 15, "sixteenth": 16, "seventeenth": 17, "eighteenth": 18, "nineteenth": 19,
            "twentieth": 20, "thirtieth": 30}
ALIASES = {"doctor": "dr"}
CURRENCY = {"rupees", "rupee", "rs"}


def small(w):
    """0-99 for one number word, else None."""
    for table in (UNITS, TEENS, TENS):
        if w in table:
            return table[w]
    return None


def digits_value(w):
    """A written number ("1,290", "2.5", "₹20", "5%"): (value, percent) or None."""
    s = w.lstrip("₹")
    percent = s.endswith("%")
    s = s.rstrip("%").replace(",", "")
    if not s or not (s[0].isdigit()):
        return None
    try:
        return float(s), percent
    except ValueError:
        return None


def show(value):
    """12000000.0 -> "12000000", 2.5 -> "2.5"."""
    if value == int(value):
        return str(int(value))
    return ("%.6f" % value).rstrip("0").rstrip(".")


def ordinal(n):
    suffix = "th" if 10 <= n % 100 <= 13 else {1: "st", 2: "nd", 3: "rd"}.get(n % 10, "th")
    return f"{n}{suffix}"


def is_hour(w):
    """1-12 said or written ("eight", "10"), else None."""
    if w in UNITS:
        v = UNITS[w]
    elif w in ("ten", "eleven", "twelve"):
        v = TEENS[w]
    elif w.isdigit():
        v = int(w)
    else:
        return None
    return v if 1 <= v <= 12 else None


def minute_at(ws, i):
    """Minutes 10-59 said at i ("thirty", "forty five", "fifteen", "oh five"): (minutes, next) or None."""
    if i >= len(ws):
        return None
    w = ws[i]
    if w in ("oh", "o") and i + 1 < len(ws) and ws[i + 1] in UNITS and UNITS[ws[i + 1]] > 0:
        return UNITS[ws[i + 1]], i + 2
    if w in TEENS:
        return TEENS[w], i + 1
    if w in TENS and TENS[w] <= 50:
        if i + 1 < len(ws) and ws[i + 1] in UNITS and UNITS[ws[i + 1]] > 0:
            return TENS[w] + UNITS[ws[i + 1]], i + 2
        return TENS[w], i + 1
    if len(w) == 2 and w.isdigit() and 10 <= int(w) <= 59:
        return int(w), i + 1
    return None


def time_with_am_pm(w, following):
    """"9.30pm" -> ("9:30", "pm"), "9.30" before "pm" -> ("9:30", None), "9pm" -> ("9", "pm"); None for anything else."""
    joined = w[-2:] if len(w) > 2 and w[-2:] in ("am", "pm") else None
    if joined is None and following not in ("am", "pm"):
        return None
    parts = (w if joined is None else w[:-2]).replace(":", ".").split(".")
    if len(parts) > 2 or len(parts[0]) > 2 or not parts[0].isdigit() or not 1 <= int(parts[0]) <= 12:
        return None
    if len(parts) == 1:
        return None if joined is None else (str(int(parts[0])), joined)
    if len(parts[1]) == 2 and parts[1].isdigit() and parts[1][0] < "6":
        return f"{int(parts[0])}:{parts[1]}", joined
    return None


def canon(ws):
    """What normalized words say: [(token, start, end)], numbers as their value, times as H:MM, ordinals as 5th."""
    out = []
    i = 0
    n = len(ws)
    while i < n:
        w = ws[i]
        # "half past ten", "quarter past ten", "quarter to eight"
        if w in ("half", "quarter") and i + 2 < n and ws[i + 1] in ("past", "to") and is_hour(ws[i + 2]):
            h = is_hour(ws[i + 2])
            if ws[i + 1] == "past":
                out.append((f"{h}:{30 if w == 'half' else 15:02d}", i, i + 3))
            elif w == "quarter":
                out.append((f"{12 if h == 1 else h - 1}:45", i, i + 3))
            else:
                out.append((w, i, i + 1))
                i += 1
                continue
            i += 3
            continue
        # the recogniser's "9.30pm", "9.30 pm", "9pm": the time, then am or pm
        clock = time_with_am_pm(w, ws[i + 1] if i + 1 < n else "")
        if clock:
            out.append((clock[0], i, i + 1))
            if clock[1]:
                out.append((clock[1], i, i + 1))
            i += 1
            continue
        # "three thirty", "nine thirty", "four fifteen": an hour, then minutes
        if is_hour(w) and not w.isdigit() and minute_at(ws, i + 1):
            m, after = minute_at(ws, i + 1)
            out.append((f"{is_hour(w)}:{m:02d}", i, after))
            i = after
            continue
        # digits said one by one: "two zero four", "nine eight four five double zero seven one three six"
        j, seq = i, ""
        while j < n:
            if ws[j] in UNITS:
                seq += str(UNITS[ws[j]])
                j += 1
            elif len(ws[j]) == 1 and ws[j].isdigit():
                seq += ws[j]
                j += 1
            elif ws[j] in ("double", "triple") and j + 1 < n and ws[j + 1] in UNITS:
                seq += str(UNITS[ws[j + 1]]) * (2 if ws[j] == "double" else 3)
                j += 2
            else:
                break
        if len(seq) >= 2 and j - i >= 2 and not (j < n and (ws[j] in SCALES or ws[j] in TENS or ws[j] == "point")):
            out.append((seq, i, j))
            i = j
            continue
        # ordinals: "fifth", "twenty first", "19th"
        if w in ORDINALS:
            out.append((ordinal(ORDINALS[w]), i, i + 1))
            i += 1
            continue
        if w in TENS and i + 1 < n and ws[i + 1] in ORDINALS and ORDINALS[ws[i + 1]] < 10:
            out.append((ordinal(TENS[w] + ORDINALS[ws[i + 1]]), i, i + 2))
            i += 2
            continue
        # a year said in pairs: "twenty twenty six", "nineteen ninety five"
        if (w in TENS or w in TEENS) and i + 1 < n and (ws[i + 1] in TENS or ws[i + 1] in TEENS):
            first = small(w)
            second, after = small(ws[i + 1]), i + 2
            if ws[i + 1] in TENS and after < n and ws[after] in UNITS and UNITS[ws[after]] > 0:
                second += UNITS[ws[after]]
                after += 1
            out.append((str(first * 100 + second), i, after))
            i = after
            continue
        # a number: written ("1,290", "₹2.5", "5%"), said ("one lakh twenty nine thousand"), or both
        number = read_number(ws, i)
        if number:
            value, percent, after = number
            text = show(value) + ("%" if percent else "")
            if after < n and ws[after] in ("percent", "%"):
                text, after = show(value) + "%", after + 1
            if after < n and ws[after] in CURRENCY:
                after += 1
            out.append((text, i, after))
            i = after
            continue
        # a letter and the digits after it: "b four zero two" is "b402" ("a" and "i" are words)
        if len(w) == 1 and w.isalpha() and w not in ("a", "i") and i + 1 < n:
            rest = canon(ws[i + 1:i + 6])
            if rest and rest[0][0].isdigit() and rest[0][1] == 0:
                out.append((w + rest[0][0], i, i + 1 + rest[0][2]))
                i += 1 + rest[0][2]
                continue
        if w in CURRENCY:
            i += 1
            continue
        out.append((ALIASES.get(w, w), i, i + 1))
        i += 1
    return out


def read_number(ws, i):
    """A number starting at i: (value, percent, next) or None. Said, written, or both ("1 crore 20 lakh")."""
    total, current, j, percent = 0.0, 0.0, i, False
    last = None  # None, "digits", "unit", "teen", "tens", "hundred", "scale"
    while j < len(ws):
        w = ws[j]
        if w.endswith("%") and small(w[:-1]) is not None and last is None:  # Block 7's "five%"
            current, percent, last, j = float(small(w[:-1])), True, "digits", j + 1
            break
        written = digits_value(w)
        if written and last in (None, "scale"):
            current += written[0]
            percent = written[1]
            last, j = "digits", j + 1
            if percent:
                break
            continue
        if w in UNITS and last in (None, "tens", "hundred", "scale"):
            current += UNITS[w]
            last, j = "unit", j + 1
            continue
        if w in TEENS and last in (None, "hundred", "scale"):
            current += TEENS[w]
            last, j = "teen", j + 1
            continue
        if w in TENS and last in (None, "hundred", "scale"):
            current += TENS[w]
            last, j = "tens", j + 1
            continue
        if w in SCALES and last in ("digits", "unit", "teen", "tens", "hundred"):
            if SCALES[w] == 100 and last != "hundred":
                current, last, j = current * 100, "hundred", j + 1
                continue
            if SCALES[w] > 100:
                total += current * SCALES[w]
                current, last, j = 0.0, "scale", j + 1
                continue
        if w == "point" and last in ("digits", "unit", "teen", "tens") and j + 1 < len(ws) and ws[j + 1] in UNITS:
            k, frac = j + 1, ""
            while k < len(ws) and ws[k] in UNITS:
                frac += str(UNITS[ws[k]])
                k += 1
            current += float("0." + frac)
            last, j = "digits", k
            continue
        break
    if last is None:
        return None
    return total + current, percent, j


# ---- a session -----------------------------------------------------------------------------------------------


class Word:
    """One typed word of a session, with where it came from."""

    def __init__(self, text, utterance, index):
        self.text = text["text"]
        self.norm = norm(text["text"])
        self.doubt = text.get("doubt") or "none"
        self.conf = text.get("conf")
        self.heard = list(text.get("heard") or [])
        self.utterance = utterance
        self.index = index


def read_session(path):
    utterances = []
    with open(path, encoding="utf-8") as lines:
        for number, line in enumerate(lines, 1):
            line = line.strip()
            if not line:
                continue
            try:
                record = json.loads(line)
            except json.JSONDecodeError as e:
                raise SystemExit(f"{path}:{number}: not JSON ({e})")
            if record.get("type") == "feedback.utterance":
                utterances.append(record)
    return utterances


def stream(utterances):
    """Every typed word of the session in order (dictations without a typed-word map: their text, unmapped)."""
    out = []
    for u in utterances:
        typed = u.get("typed")
        if typed is None:
            typed = [{"text": t, "heard": None, "doubt": None, "conf": None} for t in (u.get("typed_text") or "").split()]
        for i, t in enumerate(typed):
            w = Word(t, u, i)
            if t.get("heard") is None:
                w.heard = None
            if w.norm:
                out.append(w)
    return out


def read_script(path):
    with open(path, encoding="utf-8", newline="") as f:
        rows = list(csv.DictReader(f, delimiter="\t"))
    for r in rows:
        if not {"id", "say", "expected"} <= set(r):
            raise SystemExit(f"{path}: needs columns id, say, expected")
    return rows


# ---- finding a line and lining it up -------------------------------------------------------------------------


def fit(expected, typed):
    """
    Fitting alignment of every expected token against some stretch of typed tokens (both lists of strings):
    (matched, start, end) for the best stretch. Ties go to the longer stretch: a misheard word at the edge of a
    line ("Rahu" for Rahul) is taken as that word, not left out.
    """
    m, n = len(expected), len(typed)
    if m == 0 or n == 0:
        return 0, 0, 0
    MATCH, MISS, GAP = 2, -1, -1
    # score[i][j]: best for expected[:i] ending at typed[:j]; start[i][j]: where that stretch starts
    score = [[0] * (n + 1) for _ in range(m + 1)]
    start = [[j for j in range(n + 1)] for _ in range(m + 1)]
    hits = [[0] * (n + 1) for _ in range(m + 1)]
    for i in range(1, m + 1):
        score[i][0] = i * GAP
        start[i][0] = 0
        for j in range(1, n + 1):
            same = expected[i - 1] == typed[j - 1]
            options = [
                (score[i - 1][j - 1] + (MATCH if same else MISS), start[i - 1][j - 1], hits[i - 1][j - 1] + same),
                (score[i - 1][j] + GAP, start[i - 1][j], hits[i - 1][j]),
                (score[i][j - 1] + GAP, start[i][j - 1], hits[i][j - 1]),
            ]
            best = max(options, key=lambda o: (o[0], o[2], -o[1]))
            score[i][j], start[i][j], hits[i][j] = best
    best_j = max(range(1, n + 1), key=lambda j: (score[m][j], hits[m][j], j - start[m][j], -j))
    return hits[m][best_j], start[m][best_j], best_j


def align(a, b):
    """Word-level alignment of two lists of strings: [(i or None, j or None)], equal pairs and differences."""
    m, n = len(a), len(b)
    cost = [[0] * (n + 1) for _ in range(m + 1)]
    for i in range(m + 1):
        cost[i][0] = i
    for j in range(n + 1):
        cost[0][j] = j
    for i in range(1, m + 1):
        for j in range(1, n + 1):
            cost[i][j] = min(cost[i - 1][j - 1] + (0 if a[i - 1] == b[j - 1] else 1), cost[i - 1][j] + 1, cost[i][j - 1] + 1)
    pairs, i, j = [], m, n
    while i > 0 or j > 0:
        if i > 0 and j > 0 and cost[i][j] == cost[i - 1][j - 1] + (0 if a[i - 1] == b[j - 1] else 1):
            pairs.append((i - 1, j - 1))
            i, j = i - 1, j - 1
        elif i > 0 and cost[i][j] == cost[i - 1][j] + 1:
            pairs.append((i - 1, None))
            i -= 1
        else:
            pairs.append((None, j - 1))
            j -= 1
    pairs.reverse()
    return pairs


def spans(pairs, a, b):
    """The differences, grouped: [(expected indices, typed indices)]; a lone word for word swap stands alone."""
    groups, current = [], ([], [])
    for i, j in pairs:
        if i is not None and j is not None and a[i] == b[j]:
            if current[0] or current[1]:
                groups.append(current)
            current = ([], [])
            continue
        if i is not None:
            current[0].append(i)
        if j is not None:
            current[1].append(j)
    if current[0] or current[1]:
        groups.append(current)
    out = []
    for e, t in groups:
        # "costs ₹1,20,00,000" vs "cost 1 crore ₹20 lakh": the word swap is its own error
        while len(e) > 1 and len(t) > 1 and a[e[0]].isalpha() and b[t[0]].isalpha() and not number_word(a[e[0]]) and not number_word(b[t[0]]):
            out.append(([e[0]], [t[0]]))
            e, t = e[1:], t[1:]
        tail = []
        while len(e) > 1 and len(t) > 1 and a[e[-1]].isalpha() and b[t[-1]].isalpha() and not number_word(a[e[-1]]) and not number_word(b[t[-1]]):
            tail.insert(0, ([e[-1]], [t[-1]]))
            e, t = e[:-1], t[:-1]
        out.append((e, t))
        out.extend(tail)
    return out


def number_word(w):
    return w in UNITS or w in TEENS or w in TENS or w in SCALES or w in ORDINALS or w in ("point", "double", "triple", "half", "quarter", "past")


def said(ws):
    return " ".join(t for t, _, _ in canon(ws))


class Error:
    def __init__(self, line, expected, typed, kind, at=()):
        self.line = line
        self.expected = expected  # list of expected words (as in the TSV)
        self.typed = typed  # list of Word
        self.kind = kind  # hearing, formatting, unknown
        self.at = tuple(at)  # places of the expected words in the line; for extra words, (place before, "extra")

    @property
    def colored(self):
        return any(w.doubt in ("red", "yellow") for w in self.typed)


def heard_words(typed, context):
    """The heard words behind these typed words; for a missing word, those heard but not typed around it."""
    if typed:
        if any(w.heard is None for w in typed):
            return None
        u = typed[0].utterance
        if any(w.utterance is not u for w in typed):
            return None
        idx = sorted({h for w in typed for h in w.heard})
        return [u["heard"][h]["w"] for h in idx if h < len(u.get("heard") or [])]
    before, after = context
    if before is None or after is None or before.utterance is not after.utterance or before.heard is None or after.heard is None:
        return None
    u = before.utterance
    lo = max(before.heard) + 1 if before.heard else 0
    hi = min(after.heard) if after.heard else lo
    return [u["heard"][h]["w"] for h in range(lo, hi)]


def classify(expected_words, typed, context):
    heard = heard_words(typed, context)
    if heard is None:
        return "unknown"
    return "formatting" if said(words(" ".join(heard))) == said(expected_words) else "hearing"


class LineScore:
    def __init__(self, row, matched, words_expected, errors, typed_at=None, utterances=()):
        self.id = row["id"]
        self.expected = row["expected"]
        self.matched = matched
        self.words = words_expected
        self.errors = errors
        self.typed_at = typed_at or {}  # place of an expected word -> the typed word lined up with it
        self.utterances = list(utterances)  # the dictations it was typed by


def score_session(script, utterances):
    """Every script line found in the session, with its errors (lines in script order)."""
    typed = stream(utterances)
    typed_norm = [w.norm for w in typed]
    typed_canon = canon(typed_norm)
    canon_tokens = [t for t, _, _ in typed_canon]
    found = []
    for row in script:
        expected_norm = words(row["expected"])
        expected_canon = [t for t, _, _ in canon(expected_norm)]
        hits, start, end = fit(expected_canon, canon_tokens)
        if not expected_canon or hits < math.ceil(FOUND_AT * len(expected_canon)):
            continue
        s, e = typed_canon[start][1], typed_canon[end - 1][2]
        found.append((hits / len(expected_canon), hits, row, s, e))
    # one stretch of typed words belongs to one line: the best fits first; a later one is trimmed at its edges
    taken, chosen = [], []
    for share, hits, row, s, e in sorted(found, key=lambda f: (-f[0], -f[1])):
        for ts, te in taken:
            if ts <= s < te:
                s = te
            if ts < e <= te:
                e = ts
        if s >= e or any(s < te and ts < e for ts, te in taken):
            continue
        taken.append((s, e))
        chosen.append((row, s, e, hits))
    order = {row["id"]: k for k, row in enumerate(script)}
    lines = []
    for row, s, e, hits in sorted(chosen, key=lambda c: order[c[0]["id"]]):
        expected_raw = row["expected"].split()
        expected_norm = [norm(w) for w in expected_raw]
        keep = [k for k, w in enumerate(expected_norm) if w]
        exp = [expected_norm[k] for k in keep]
        window = typed[s:e]
        pairs = align(exp, [w.norm for w in window])
        errors = []
        for ei, ti in spans(pairs, exp, [w.norm for w in window]):
            ws = [window[t] for t in ti]
            context = (None, None)
            if not ti:
                before, after = neighbours(pairs, ei)
                context = (None if before is None else window[before], None if after is None else window[after])
            exp_words = [exp[k] for k in ei]
            at = ei or [next((i for i, _ in reversed(pairs[:pairs.index((None, ti[0]))]) if i is not None), -1), "extra"]
            errors.append(Error(row["id"], [expected_raw[keep[k]] for k in ei], ws, classify(exp_words, ws, context), at))
        typed_at = {i: window[j] for i, j in pairs if i is not None and j is not None}
        by = {id(w.utterance): w.utterance for w in window}
        lines.append(LineScore(row, hits, len(exp), errors, typed_at, by.values()))
    return lines


def neighbours(pairs, ei):
    """The typed words just before and just after the expected words ei in the alignment (indices or None)."""
    first = next(k for k, (i, _) in enumerate(pairs) if i == ei[0])
    last = next(k for k, (i, _) in enumerate(pairs) if i == ei[-1])
    before = next((j for _, j in reversed(pairs[:first]) if j is not None), None)
    after = next((j for _, j in pairs[last + 1:] if j is not None), None)
    return before, after


def totals(lines):
    errors = [e for line in lines for e in line.errors]
    hearing = [e for e in errors if e.kind == "hearing"]
    return {
        "lines": len(lines),
        "words": sum(line.words for line in lines),
        "errors": len(errors),
        "hearing": len(hearing),
        "formatting": sum(e.kind == "formatting" for e in errors),
        "unknown": sum(e.kind == "unknown" for e in errors),
        "hearing_colored": sum(e.colored for e in hearing),
    }


def totals_line(t):
    """The same sentence the console's report prints."""
    return (f"script lines: {t['lines']} found, {t['words']} expected words, {t['errors']} error(s): "
            f"{t['hearing']} hearing, {t['formatting']} formatting, {t['unknown']} unknown; "
            f"misheard words colored: {t['hearing_colored']} of {t['hearing']}")


# ---- two runs of the same script ------------------------------------------------------------------------------


class Change:
    """One difference between two runs: what is wrong in one of them, or wrong in both but typed differently."""

    def __init__(self, line, what, before, after, unboosted_right=False):
        self.line = line
        self.what = what  # fixed, new, changed, line lost, line found
        self.before = before  # text
        self.after = after  # text
        self.unboosted_right = unboosted_right  # new: the same audio decoded without hotwords had it right


def right_without_hotwords(line, error):
    """
    The decode without hotwords of the same audio says what the script expects at this error: its expected words
    with the word on each side, in one piece. False when the log has no such decode.
    """
    expected = [w for w in words(line.expected)]
    if "extra" in error.at:
        first, last = error.at[0], error.at[0] + 1  # the words the extra ones stand between
    else:
        first, last = min(error.at) - 1, max(error.at) + 1
    around = said(expected[max(0, first):last + 1])
    return bool(around) and any(f" {around} " in f" {said(words(u.get('unboosted_text') or ''))} " for u in line.utterances)


def compare(before, after):
    """
    Two scorings of the same script: (changes, unchanged errors). Errors are matched by line and by the expected
    words they are about. fixed: wrong before, right now. new: right before, wrong now. changed: wrong both times,
    typed differently. A line found in one run only is "line lost" or "line found", not a list of its words.
    """
    a, b = {line.id: line for line in before}, {line.id: line for line in after}
    order = list(dict.fromkeys([line.id for line in before] + [line.id for line in after]))
    order.sort(key=lambda i: (i.rstrip("0123456789"), int("".join(c for c in i if c.isdigit()) or 0)))
    changes, same = [], 0
    for line_id in order:
        x, y = a.get(line_id), b.get(line_id)
        if x is None or y is None:
            found = x or y
            changes.append(Change(line_id, "line lost" if y is None else "line found", found.expected if x else "(not found)",
                                  found.expected if y else "(not found)"))
            continue
        matched = set()
        for e in x.errors:
            partners = [k for k, f in enumerate(y.errors) if set(e.at) - {"extra"} & set(f.at) and ("extra" in e.at) == ("extra" in f.at)]
            if not partners:
                now = " ".join(dict.fromkeys(y.typed_at[k].text for k in e.at if k in y.typed_at)) if "extra" not in e.at else "(gone)"
                changes.append(Change(line_id, "fixed", typed_text(e), now))
                continue
            f = y.errors[partners[0]]
            matched.update(partners)
            if [w.norm for w in e.typed] == [w.norm for p in partners for w in y.errors[p].typed]:
                same += 1
            else:
                changes.append(Change(line_id, "changed", typed_text(e), " ... ".join(typed_text(y.errors[p]) for p in partners)
                                      + f"  (expected: {' '.join(f.expected) or 'nothing'})"))
        for k, f in enumerate(y.errors):
            if k not in matched:
                was = " ".join(dict.fromkeys(x.typed_at[i].text for i in f.at if i in x.typed_at)) if "extra" not in f.at else "(nothing)"
                changes.append(Change(line_id, "new", was or " ".join(f.expected), typed_text(f), right_without_hotwords(y, f)))
    return changes, same


def typed_text(error):
    return " ".join(w.text for w in error.typed) or "(nothing)"


def change_lines(changes, same):
    """The comparison as printed."""
    if not changes:
        return [f"  nothing changed ({same} error(s) the same in both)"]
    out = [f"  {c.line:<4} {c.what:<10}  {c.before:<28} -> {c.after}" + ("  (right without hotwords)" if c.unboosted_right else "") for c in changes]
    count = {what: sum(c.what == what for c in changes) for what in ("fixed", "new", "changed", "line lost", "line found")}
    worse = sum(c.unboosted_right for c in changes)
    out.append("  " + ", ".join(f"{n} {what}" + (f" ({worse} of them right in the same audio without hotwords)" if what == "new" and worse else "")
                                for what, n in count.items() if n) + f"; {same} error(s) the same in both")
    return out


def extra_hotwords(path):
    """Whether the run had --extra-hotwords: True or False, or None in a log from before it was recorded."""
    with open(path, encoding="utf-8") as lines:
        for line in lines:
            if '"feedback.session"' in line:
                return json.loads(line).get("extra_hotwords")
    return None


def compare_runs(script, before, after, min_lines):
    """--compare: the two runs' totals and what differs, as printed. None when one of them is not a run of the script."""
    out, scored = [], []
    for name, path in (("a", before), ("b", after)):
        lines = score_session(script, read_session(path))
        extra = {True: "with extra hotwords", False: "without extra hotwords", None: "extra hotwords not recorded"}[extra_hotwords(path)]
        out.append(f"{name}: {os.path.basename(path)} ({extra})")
        if len(lines) < min_lines:
            print("\n".join(out + [f"   {len(lines)} of {len(script)} script lines found: not a run of the script (--min-lines {min_lines})"]))
            return None
        missing = [r["id"] for r in script if r["id"] not in {line.id for line in lines}]
        out.append("   " + totals_line(totals(lines)) + (f"; not found: {', '.join(missing)}" if missing else ""))
        scored.append(lines)
    return out + ["a -> b:"] + change_lines(*compare(*scored))


# ---- typing a session's words again --------------------------------------------------------------------------


def dotnet():
    """The .NET CLI: on PATH, or installed per user (%USERPROFILE%\\.dotnet, as scripts/run.ps1 looks for it)."""
    found = shutil.which("dotnet")
    if found:
        return found, os.environ
    home = os.path.join(os.path.expanduser("~"), ".dotnet")
    exe = os.path.join(home, "dotnet.exe" if os.name == "nt" else "dotnet")
    if os.path.exists(exe):
        return exe, {**os.environ, "DOTNET_ROOT": home}
    raise SystemExit("dotnet was not found on PATH or in %USERPROFILE%\\.dotnet.")


def replay_text(path, build=True):
    """The session's heard words typed again through Block 7 as it is now: the new session file's path."""
    out = os.path.join(REPLAY_DIR, os.path.basename(path))
    exe, env = dotnet()
    command = [exe, "run", "--project", os.path.join(ROOT, "src", "Assistant.Voice")] + ([] if build else ["--no-build"])
    run = subprocess.run(command + ["--", "--replay-text", os.path.abspath(path), out], env=env, capture_output=True, text=True, encoding="utf-8")
    if run.returncode != 0:
        raise SystemExit(f"Assistant.Voice --replay-text failed:\n{run.stdout}{run.stderr}")
    return out


def describe(word):
    conf = "-" if word.conf is None else f"{word.conf:.2f}"
    return f"{word.text}({word.doubt} {conf})"


def main(argv=None):
    parser = argparse.ArgumentParser(description="Score dictated script lines against the known answer.")
    parser.add_argument("sessions", nargs="*", help="session .jsonl files (default: every one in demo/output/feedback)")
    parser.add_argument("--script", default=DEFAULT_SCRIPT, help="the script TSV (id, say, expected)")
    parser.add_argument("--min-lines", type=int, default=MIN_LINES, help=f"lines a session needs to be scored (default {MIN_LINES})")
    parser.add_argument("--replay-text", action="store_true",
                        help="type each session's heard words again through Block 7 as it is now, and score that")
    parser.add_argument("--compare", nargs=2, metavar=("A", "B"),
                        help="two runs of the script: which errors of A are fixed in B, and which are new")
    args = parser.parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")  # the rupee sign, when the output goes to a file

    script = read_script(args.script)
    if args.compare:
        out = compare_runs(script, *args.compare, args.min_lines)
        if out:
            print("\n".join(out))
        return 0 if out else 1
    paths = args.sessions or sorted(glob.glob(os.path.join(DEFAULT_DIR, "*.jsonl")))
    if not paths:
        print(f"No sessions: none given and none in {os.path.normpath(DEFAULT_DIR)}.", file=sys.stderr)
        return 1
    every, scored = [], 0
    for path in paths:
        then = None
        if args.replay_text:
            then = score_session(script, read_session(path))
            if len(then) >= args.min_lines:
                path = replay_text(path, build=scored == 0)
        lines = score_session(script, read_session(path))
        missing = [r["id"] for r in script if r["id"] not in {line.id for line in lines}]
        if len(lines) < args.min_lines:
            print(f"== {os.path.basename(path)}: {len(lines)} of {len(script)} script lines found: not scored "
                  f"(fewer than {args.min_lines}; an older script?)\n")
            continue
        scored += 1
        every.extend(lines)
        print(f"== {os.path.basename(path)}: {len(lines)} of {len(script)} script lines found"
              + (f" (not found: {', '.join(missing)})" if missing else ""))
        for line in lines:
            for e in line.errors:
                typed = " ".join(w.text for w in e.typed) or "(nothing)"
                print(f"  {e.line:<4} {e.kind:<10}  expected: {' '.join(e.expected) or '(nothing)':<22} typed: {typed:<26} "
                      + " ".join(describe(w) for w in e.typed))
        if lines:
            print("  " + totals_line(totals(lines)))
        if then is not None:
            print("  as typed in the live run:\n  " + totals_line(totals(then)))
            print("  live run -> Block 7 now:")
            print("\n".join(change_lines(*compare(then, lines))))
        print()
    if scored > 1:
        print("all scored sessions: " + totals_line(totals(every)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
