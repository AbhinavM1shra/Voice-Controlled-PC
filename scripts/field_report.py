#!/usr/bin/env python3
"""Field-test report for screen perception (Week 4).

Reads logs/voice-log.jsonl (and logs/act-log.jsonl when it is there) and prints:
  * how often commands ran, asked, were dropped or failed, overall and by control source
    (UI Automation, ocr, uia_ocr) and by match-score band, so the source factors in
    data/understand.yaml (perception.ocr_factor, perception.uia_ocr_factor) can be set;
  * how often OCR ran, why (sparse, unnamed, app, second_chance, cached, timeout), what it added and
    how long it took, so perception.sparse_below, unnamed_at_least and timeout_ms can be set;
  * click_number and grid use, the bar questions, and the commonest failures.

The logs hold counts, scores and names of actions only, never the words, and so does this report.

Usage:  python scripts/field_report.py [logs folder] [--session ID | --last] [--since 2026-12-16T15:00]
"""
import argparse
import json
import os
import statistics
import sys
from collections import Counter, defaultdict


def read_jsonl(path):
    if not os.path.exists(path):
        return []
    rows = []
    with open(path, encoding="utf-8-sig") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                rows.append(json.loads(line))
            except json.JSONDecodeError:
                pass
    return rows


def pct(n, d):
    return "  -  " if d == 0 else f"{100.0 * n / d:5.1f}%"


def ms_stats(values):
    values = [v for v in values if isinstance(v, (int, float))]
    if not values:
        return "no data"
    values.sort()
    p95 = values[min(len(values) - 1, int(round(0.95 * (len(values) - 1))))]
    return f"median {statistics.median(values):.0f} ms, p95 {p95:.0f} ms, max {values[-1]:.0f} ms (n={len(values)})"


def score_band(score):
    if not isinstance(score, (int, float)):
        return "no score"
    if score >= 0.999:
        return "1.00 exact"
    for low in (0.95, 0.9, 0.85, 0.8, 0.75, 0.7):
        if score >= low:
            return f"{low:.2f}+"
    return "below 0.70"


OUTCOMES = ("done", "already", "needs_confirm", "dropped", "failed", "cancelled")


def outcome_of(status):
    return status if status in OUTCOMES else (status or "none")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("logs", nargs="?", default="logs", help="folder holding voice-log.jsonl (default: logs)")
    ap.add_argument("--session", help="only this run (the session id in each log line)")
    ap.add_argument("--last", action="store_true", help="only the latest run")
    ap.add_argument("--since", help="only lines at or after this local time, e.g. 2026-12-16T15:00")
    args = ap.parse_args()

    voice = read_jsonl(os.path.join(args.logs, "voice-log.jsonl"))
    act = read_jsonl(os.path.join(args.logs, "act-log.jsonl"))
    if not voice:
        sys.exit(f"No voice-log.jsonl in {args.logs}")

    session = args.session
    if args.last:
        session = voice[-1].get("session")

    def keep(row):
        if session and row.get("session") != session:
            return False
        if args.since and (row.get("time") or "") < args.since:
            return False
        return True

    voice = [r for r in voice if keep(r)]
    act = [r for r in act if keep(r)]
    utterances = [r for r in voice if "routes" in r]
    ocr_lines = [r for r in voice if r.get("kind") == "ocr"]
    steps = [r for r in voice if r.get("kind") == "plan_step"]

    print(f"Field report: {len(utterances)} utterances" + (f", session {session}" if session else "")
          + (f", since {args.since}" if args.since else ""))
    print()

    # Outcomes per utterance: the first action's status (a chained utterance counts each action).
    overall = Counter()
    by_source = defaultdict(Counter)
    by_band = defaultdict(Counter)
    by_action = defaultdict(Counter)
    errors = Counter()
    questions = Counter()
    numbers = Counter()
    for u in utterances:
        routes = u.get("routes") or []
        acts = u.get("actions") or []
        for i, a in enumerate(acts):
            route = routes[i] if i < len(routes) else (routes[-1] if routes else {})
            out = outcome_of(a.get("status"))
            overall[out] += 1
            action = route.get("action") or "none"
            by_action[action][out] += 1
            if out == "needs_confirm":
                questions[a.get("gate_reason") or a.get("say") or "?"] += 1
            if a.get("error"):
                errors[f"{action}: {a['error']}"] += 1
            if route.get("reason") and out in ("dropped", "failed"):
                errors[f"{action}: {route['reason']}"] += 1
            if action in ("invoke", "toggle", "focus", "expand", "collapse", "select") and route.get("match_score") is not None:
                src = route.get("control_source") or "uia"
                by_source[src][out] += 1
                by_band[(src, score_band(route.get("match_score")))][out] += 1
            if action == "click_number":
                numbers[out] += 1

    def table(title, rows):
        print(title)
        print(f"  {'':28} {'n':>5} {'done':>7} {'asked':>7} {'dropped':>7} {'failed':>7}")
        for name, c in rows:
            n = sum(c.values())
            print(f"  {name:28} {n:5d} {pct(c['done'] + c['already'], n):>7} {pct(c['needs_confirm'], n):>7}"
                  f" {pct(c['dropped'], n):>7} {pct(c['failed'], n):>7}")
        print()

    table("Outcomes, all actions", [("all", overall)])
    table("Clicks on named controls, by where the name came from", sorted(by_source.items()))
    table("... by source and match score (tunes perception.ocr_factor / uia_ocr_factor)",
          [(f"{s} {b}", c) for (s, b), c in sorted(by_band.items())])
    table("By action (top 15)", sorted(by_action.items(), key=lambda kv: -sum(kv[1].values()))[:15])
    if numbers:
        table("click_number (numbers and grid)", [("click_number", numbers)])

    # OCR use folded into utterances.
    used = [u["ocr"] for u in utterances if isinstance(u.get("ocr"), dict)]
    print(f"OCR: ran for {len(used)} of {len(utterances)} utterances ({pct(len(used), len(utterances)).strip()})")
    triggers = Counter(o.get("trigger", "?") for o in used)
    for t, n in triggers.most_common():
        print(f"  {t:28} {n:5d}")
    fresh = [o for o in used if not str(o.get("trigger", "")).endswith(("_cached", "_timeout"))]
    print(f"  total time (fresh reads):    {ms_stats([(o.get('timings_ms') or {}).get('total') for o in fresh])}")
    print(f"  capture:                     {ms_stats([(o.get('timings_ms') or {}).get('capture') for o in fresh])}")
    print(f"  ocr:                         {ms_stats([(o.get('timings_ms') or {}).get('ocr') for o in fresh])}")
    if fresh:
        print(f"  added per read:              median {statistics.median(o.get('added', 0) for o in fresh):.0f}, "
              f"named median {statistics.median(o.get('named', 0) for o in fresh):.0f}, "
              f"reads that added nothing {sum(1 for o in fresh if not o.get('added') and not o.get('named'))}")
    # Did OCR help? Outcome of utterances whose read added controls and the click used one.
    helped = sum(1 for u in utterances
                 for r in (u.get("routes") or []) if r.get("control_source") in ("ocr", "uia_ocr"))
    print(f"  commands that used an OCR control: {helped}")
    # Controls count when OCR was triggered vs not: is sparse_below right?
    with_ocr = [u.get("controls") for u in utterances if isinstance(u.get("ocr"), dict)]
    without = [u.get("controls") for u in utterances if not isinstance(u.get("ocr"), dict)]
    if with_ocr and without:
        print(f"  UIA controls when OCR ran: median {statistics.median([c for c in with_ocr if c is not None] or [0]):.0f}; "
              f"when it did not: median {statistics.median([c for c in without if c is not None] or [0]):.0f}")
    if ocr_lines:
        print(f"  measure lines (--ocr-measure / ocr command): {len(ocr_lines)}, "
              f"apps {', '.join(f'{a} {n}' for a, n in Counter(r.get('app') for r in ocr_lines).most_common(6))}")
    print()

    # Speed.
    t = [u.get("timings_ms") or {} for u in utterances]
    print("Speed")
    print(f"  end of speech -> transcript: {ms_stats([x.get('end_of_speech_to_transcript') for x in t])}")
    print(f"  transcript -> intent:        {ms_stats([x.get('transcript_to_intent') for x in t])}")
    print(f"  intent -> action done:       {ms_stats([x.get('intent_to_action_done') for x in t])}")
    print()

    if questions:
        print("Questions asked (why)")
        for q, n in questions.most_common(10):
            print(f"  {str(q):40} {n:4d}")
        print()
    if errors:
        print("Commonest failures")
        for e, n in errors.most_common(15):
            print(f"  {e:50} {n:4d}")
        print()

    if act:
        results = [r.get("result") or {} for r in act]
        verified = Counter("verified" if r.get("verified") else "unchecked" for r in results if r.get("status") == "done")
        methods = Counter(r.get("method") or "?" for r in results if r.get("status") == "done")
        print(f"Block 10: {len(results)} results; done and verified {verified['verified']}, done unchecked {verified['unchecked']}")
        print("  methods: " + ", ".join(f"{m} {n}" for m, n in methods.most_common()))
        points = [r for r in results if r.get("method") == "mouse"]
        if points:
            print(f"  clicks by position (OCR text, unnamed controls, grid): {len(points)}, "
                  + ", ".join(f"{k} {n}" for k, n in Counter(r.get("status") for r in points).most_common()))
        print()
    if steps:
        print(f"6b plan steps: {len(steps)}, " + ", ".join(f"{s} {n}" for s, n in Counter(r.get('status') for r in steps).most_common()))
        print()

    print("How to tune (data/understand.yaml, perception:)")
    print("  * ocr / uia_ocr clicks that were right but asked or dropped more than uia ones in the same score band:")
    print("    raise ocr_factor / uia_ocr_factor toward 1.0. OCR clicks that landed on the wrong thing: lower them.")
    print("  * OCR ran often and added nothing: raise unnamed_at_least or lower sparse_below.")
    print("  * a missed control that OCR would have found (second_chance often helps): raise sparse_below, or add the app to always_for.")
    print("  * p95 total time near timeout_ms: reads are being cut off; raise timeout_ms or OCR less.")


if __name__ == "__main__":
    main()
