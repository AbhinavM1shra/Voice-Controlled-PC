#!/usr/bin/env python3
"""
Scores a model on the validation set through the same OpenAI-compatible API the app uses
(OpenVINO Model Server at http://127.0.0.1:8000/v1). Run it on the current Phi-4-mini first
(the "before" number), then on the fine-tuned model.

    python eval_model.py                          # out/valid.jsonl against the running OVMS
    python eval_model.py --limit 300 --model phi4mini-menu
    python eval_model.py --data out/valid.jsonl --endpoint http://127.0.0.1:8000/v1
    python eval_model.py --category app_name --show 10   # one category, with its wrong answers

Counts an answer right as the app would act on it: the menu number must match and, for a
number other than 0, the model's probability for it must reach slm.min_answer_confidence
(0.6); a right number below that is "right but unsure" (the app drops it). Standard library only.
"""
from __future__ import annotations

import argparse
import json
import math
import re
import sys
import time
import urllib.request
from collections import Counter, defaultdict
from pathlib import Path

HERE = Path(__file__).resolve().parent


def post(url: str, body: dict, timeout: float) -> dict:
    req = urllib.request.Request(url, data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read())


def get(url: str, timeout: float) -> dict:
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return json.loads(r.read())


def menu_number(text: str) -> int | None:
    """SlmText.MenuNumber: the number the answer starts with; 0 for a word meaning none."""
    s = text.lstrip()
    m = re.match(r"\d{1,4}", s)
    if m:
        return int(m.group())
    word = re.match(r"[A-Za-z]*", s).group().lower()
    return 0 if word in {"none", "nothing", "no", "zero", "null"} else None


def known_apps(path: Path) -> list[str]:
    """known_apps from understand.yaml, simplified as Part 2 keeps them (no yaml library needed)."""
    try:
        text = path.read_text(encoding="utf-8")
    except OSError:
        return []
    m = re.search(r"^known_apps:\s*\[(.*?)\]", text, re.S | re.M)
    return [simplify(a) for a in m.group(1).split(",") if simplify(a)] if m else []


def parts(text: str) -> list[str]:
    """TextNorm.Parts: lowercase, apostrophes dropped, anything else not a letter or digit splits."""
    return re.sub(r"[^0-9a-z]+", " ", text.lower().replace("'", "").replace("\u2019", "")).split()


def simplify(text: str) -> str:
    return " ".join(parts(text))


def squash(text: str) -> str:
    return "".join(c.lower() for c in text if c.isalnum())


def contains(words: list[str], phrase: list[str]) -> bool:
    return any(words[i:i + len(phrase)] == phrase for i in range(len(words) - len(phrase) + 1))


def same_app(a: str, b: str) -> bool:
    return bool(a) and bool(b) and (a == b or a.endswith(" " + b) or b.endswith(" " + a))


def app_from_words(heard: str, apps: list[str]) -> str | None:
    """SlmEscalation.AppFromWords: the one app the words name, or None."""
    words, found = parts(heard), None
    for app in sorted(apps, key=lambda a: (-len(a), a)):
        p = app.split()
        if not contains(words, p):
            continue
        if found is None:
            found = app
        elif not contains(found.split(), p) and not same_app(found, app):
            return None
    if found:   # "notepad plus" is the start of "notepad plus plus", not Notepad
        f = found.split()
        for i in range(len(words) - len(f)):
            if words[i:i + len(f)] == f:
                longer = found + " " + words[i + len(f)]
                if any(a == longer or a.startswith(longer + " ") for a in apps):
                    return None
                break
    return found


def clean_app_name(answer: str, heard: str, apps: list[str]) -> str:
    """SlmEscalation.CleanAppName: cut a run-on answer back to what the words or an app name back up."""
    sq = squash(answer)
    if not sq:
        return answer
    words = parts(heard)
    backed = {squash(a) for a in apps} | {"".join(words[i:j]) for i in range(len(words)) for j in range(i + 1, len(words) + 1)}
    if sq in backed:
        return answer
    keep = max((len(b) for b in backed if 3 <= len(b) < len(sq) and sq.startswith(b)), default=0)
    if not keep:
        return answer
    end = letters = 0
    while letters < keep:
        if answer[end].isalnum():
            letters += 1
        end += 1
    return answer[:end]


def app_outcome(got: str, want: str) -> str:
    g, w = set(re.findall(r"[a-z0-9+]+", got.lower())), set(re.findall(r"[a-z0-9+]+", want.lower()))
    if got.lower() == want.lower():
        return "right"
    if g and (w <= g or g <= w):   # "Google Chrome" for Chrome: the app's index still finds it
        return "close"
    return "wrong"


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--data", type=Path, default=HERE / "out" / "valid.jsonl")
    ap.add_argument("--endpoint", default="http://127.0.0.1:8000/v1")
    ap.add_argument("--model", help="model id; default: the first one /models lists")
    ap.add_argument("--min-confidence", type=float, default=0.6)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--timeout", type=float, default=30)
    ap.add_argument("--category", help="score only this category (as in the table)")
    ap.add_argument("--show", type=int, default=3, help="wrong answers to print per category")
    ap.add_argument("--understand", type=Path, default=HERE.parent.parent / "data" / "understand.yaml",
                    help="for known_apps (the app-name check as the app does it)")
    args = ap.parse_args()
    apps = known_apps(args.understand)

    try:
        model = args.model or get(f"{args.endpoint}/models", args.timeout)["data"][0]["id"]
    except (OSError, IndexError, KeyError) as e:  # URLError is an OSError
        print(f"No model server answers at {args.endpoint} ({e}).\n"
              "Start it in another PowerShell window and leave it open:\n"
              "  cd C:\\Users\\krish\\Desktop\\voice\n"
              "  powershell -ExecutionPolicy Bypass -File .\\scripts\\ovms-gpu.ps1\n"
              f"Then check it with:  curl.exe {args.endpoint}/models", file=sys.stderr)
        sys.exit(1)
    rows = [json.loads(l) for l in args.data.open(encoding="utf-8")]
    meta_path = args.data.with_name(args.data.stem + ".meta.jsonl")
    metas = [json.loads(l) for l in meta_path.open(encoding="utf-8")] if meta_path.exists() else [{}] * len(rows)
    if args.category:
        keep = [i for i, m in enumerate(metas) if m.get("category") == args.category]
        rows, metas = [rows[i] for i in keep], [metas[i] for i in keep]
    if args.limit:
        rows, metas = rows[: args.limit], metas[: args.limit]
    print(f"model {model}, {len(rows)} examples from {args.data}")

    by_cat = defaultdict(Counter)
    total = Counter()
    times = []
    misses = defaultdict(list)   # category -> (heard, wanted, got)
    app_way = Counter()          # app names as the app now takes them (words first, then the model, cleaned)
    for i, (row, meta) in enumerate(zip(rows, metas), start=1):
        msgs = row["messages"]
        want = msgs[2]["content"]
        is_app = meta.get("category") == "app_name" or not msgs[1]["content"].startswith("APP: ")
        body = {"model": model, "temperature": 0, "max_tokens": 8 if is_app else 1, "logprobs": True,
                "messages": msgs[:2]}
        t0 = time.perf_counter()
        try:
            choice = post(f"{args.endpoint}/chat/completions", body, args.timeout)["choices"][0]
        except Exception as e:  # noqa: BLE001
            print(f"  {i}: request failed: {e}", file=sys.stderr)
            total["error"] += 1
            continue
        times.append(time.perf_counter() - t0)
        text = choice["message"]["content"] or ""
        tokens = (choice.get("logprobs") or {}).get("content") or []
        p = math.exp(sum(t["logprob"] for t in tokens)) if tokens else None
        cat = meta.get("category", "?")
        heard_m = re.search(r'HEARD: "(.*)"', msgs[1]["content"])
        heard_text = heard_m.group(1) if heard_m else ""
        if is_app:
            got = text.split("\n")[0].strip().strip('"\'`').rstrip(".!,;:").strip()
            outcome = app_outcome(got, want)
            named = app_from_words(heard_text, apps)
            app_way["words" if named else "model"] += 1
            app_way[app_outcome(named or clean_app_name(got, heard_text, apps), want)] += 1
        else:
            n = menu_number(text)
            if n is None:
                outcome = "invalid"
            elif str(n) != want:
                outcome = "wrong"
            elif n != 0 and p is not None and p < args.min_confidence:
                outcome = "right_unsure"
            else:
                outcome = "right"
        by_cat[cat][outcome] += 1
        total[outcome] += 1
        if outcome != "right":
            got_text = text.strip().replace("\n", " ")[:40]
            if is_app and tokens:   # the tokens as the server reports them: is <|end|> among them?
                got_text += "  tokens " + "|".join(str(t.get("token", "?")) for t in tokens)
            misses[cat].append((heard_text or "?", want, got_text, outcome, p))
        if i % 100 == 0:
            print(f"  {i} done, right so far {total['right']} ({100 * total['right'] / i:.0f}%)")

    n = sum(total.values())
    if total["close"]:
        print(f"\napp names: {total['close']} more were close, not exact (\"Google Chrome\" for Chrome): "
              "the app's own app index would still find those apps")
    if app_way["words"] + app_way["model"]:
        k = app_way["words"] + app_way["model"]
        print(f"app names as the app now takes them (the words first, else the model's answer cut back): "
              f"right {app_way['right']}, close {app_way['close']}, wrong {app_way['wrong']} of {k} "
              f"({app_way['words']} from the words, {app_way['model']} from the model)")
    print(f"\nright {total['right']} of {n} ({100 * total['right'] / max(1, n):.1f}%); right but unsure "
          f"{total['right_unsure']}; wrong {total['wrong']}; close {total['close']}; not a number {total['invalid']}; errors {total['error']}")
    if times:
        times.sort()
        print(f"latency p50 {1000 * times[len(times) // 2]:.0f} ms, p95 {1000 * times[int(len(times) * 0.95)]:.0f} ms")
    print("\n| category | right | unsure | wrong | close | not a number | n |\n| --- | --- | --- | --- | --- | --- | --- |")
    for cat, c in sorted(by_cat.items(), key=lambda kv: kv[0]):
        k = sum(c.values())
        print(f"| {cat} | {100 * c['right'] / k:.0f}% | {c['right_unsure']} | {c['wrong']} | {c['close']} | {c['invalid']} | {k} |")
    if args.show and misses:
        print("\nWrong or unsure answers (heard -> wanted, got):")
        for cat in sorted(misses):
            print(f"  {cat}:")
            for heard, want, got, outcome, p in misses[cat][: args.show]:
                prob = f" p {p:.2f}" if p is not None else ""
                print(f"    \"{heard}\" -> wanted {want!r}, got {got!r} ({outcome}{prob})")


if __name__ == "__main__":
    main()
