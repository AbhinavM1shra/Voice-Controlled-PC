#!/usr/bin/env python3
"""
Checks a generated dataset (out/) on its own terms, re-reading each prompt rather than trusting
the generator: the format, every answer against the menu in the prompt, the 0 categories, the
split, and that nothing from data/suite.yaml or bench.yaml leaked in.

    python check.py              # after python generate.py
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from collections import Counter
from pathlib import Path

import yaml

import slm_prompt as sp

HERE = Path(__file__).resolve().parent
ZERO = {"talk", "room", "filler", "question", "cant_do", "assistant", "other_app", "multi_step", "vague",
        "control_on_short", "missing"}
MAY_BE_ZERO = {"field_edit", "lists", "follow_up"}   # 0 when the command is not on this menu
CHECKS = 0


def menu_of(user: str) -> list[str]:
    block = user.split("MENU:\n", 1)[1].split("RECENT COMMANDS:", 1)[0]
    items = []
    for i, line in enumerate(block.splitlines(), start=1):
        m = re.fullmatch(r"(\d+)\. (.*)", line)
        if not m or int(m.group(1)) != i:
            raise ValueError(f"menu line {i} is {line!r}")
        items.append(m.group(2))
    return items


def plain_label(cmd_id: str, commands: dict[str, sp.Command]) -> str:
    c = commands[cmd_id]
    p = next((p for p in c.patterns if p.slot is None), None) or next(p for p in c.patterns if p.slot != "control")
    return p.text.replace("<this>", "this").replace("<number>", "").strip()


def main():
    global CHECKS
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", type=Path, default=HERE.parent.parent)
    ap.add_argument("--out", type=Path, default=HERE / "out")
    args = ap.parse_args()
    commands = {c.id: c for c in sp.load_commands(args.repo / "data" / "commands.yaml")}
    exclude = set()
    for f in ("suite.yaml", "bench.yaml"):
        for row in yaml.safe_load((args.repo / "data" / f).read_text(encoding="utf-8")) or []:
            if isinstance(row, dict) and row.get("say"):
                exclude.add(sp.heard_text(str(row["say"]).replace(" / ", " ")))
                for part in str(row["say"]).split(" / "):
                    exclude.add(sp.heard_text(part))
    holdout = {a["app"] for a in yaml.safe_load((HERE / "screens.yaml").read_text(encoding="utf-8"))["apps"] if a.get("holdout")}

    problems: list[str] = []

    def fail(split, i, msg):
        if len(problems) < 40:
            problems.append(f"{split}:{i + 1}: {msg}")
        else:
            problems.append("")

    users = {}
    report = {}
    for split in ("train", "valid"):
        rows = [json.loads(l) for l in (args.out / f"{split}.jsonl").open(encoding="utf-8")]
        metas = [json.loads(l) for l in (args.out / f"{split}.meta.jsonl").open(encoding="utf-8")]
        assert len(rows) == len(metas)
        users[split] = set()
        answers = Counter()
        directions = Counter()
        longest = 0
        for i, (row, m) in enumerate(zip(rows, metas)):
            msgs = row["messages"]
            CHECKS += 1
            if [x["role"] for x in msgs] != ["system", "user", "assistant"]:
                fail(split, i, "roles")
                continue
            system, user, answer = (x["content"] for x in msgs)
            longest = max(longest, len(system) + len(user))
            heard = re.search(r'HEARD: "(.*)"\n$', user).group(1)
            if heard != sp.heard_text(heard):
                fail(split, i, f"heard not normalised: {heard!r}")
            if heard in exclude:
                fail(split, i, f"from suite/bench: {heard!r}")
            if m["category"] == "app_name":
                if system != sp.APP_SYSTEM or not answer.strip() or user != f'HEARD: "{heard}"\n':
                    fail(split, i, "app-name format")
                continue
            if system != sp.SYSTEM:
                fail(split, i, "system prompt differs from SlmPrompt.System")
            if not user.startswith("APP: ") or "\nFOCUSED FIELD: " not in user or "\nRECENT COMMANDS: " not in user:
                fail(split, i, "user prompt layout")
            users[split].add(user)
            menu = menu_of(user)
            n = int(answer)
            answers[n] += 1
            if not 0 <= n <= len(menu):
                fail(split, i, f"answer {n} not on a {len(menu)}-item menu")
                continue
            text = menu[n - 1] if n else "0"
            if text != m["label_text"]:
                fail(split, i, f"answer {n} is {text!r}, meta says {m['label_text']!r}")
            if m["app"] in holdout and split == "train":
                fail(split, i, f"held-out app {m['app']} in train")
            cat, intent = m["category"], m["intent"]
            if cat in ZERO and n != 0:
                fail(split, i, f"{cat} must be 0, is {text!r}")
            if cat == "control_on_short" and any(not re.match(r"^(open|switch|close|minimise|go back|scroll|show|captions|next|previous|select|delete|copy|paste|undo|restore|start|new|indent|outdent|exit)", t) for t in menu):
                fail(split, i, "short question with a control item")
            if cat not in ZERO and cat not in MAY_BE_ZERO and n == 0:
                fail(split, i, f"{cat} should pick an item ({heard!r})")
            # the answer means what was intended
            if n and intent[0] == "cmd":
                want = plain_label(intent[1], commands)
                if text != want and not text.startswith("click "):   # click = the alt control
                    fail(split, i, f"wanted {want!r}, answer is {text!r} ({heard!r})")
                if intent[1] in ("scroll_up", "scroll_down"):
                    directions[intent[1]] += 1
            if n and intent[0] == "ctl":
                name = intent[2]
                if not (text.endswith(" " + name) or text in ("go back", "close window", "minimise window", "undo", "copy", "paste")):
                    fail(split, i, f"control {name!r}, answer is {text!r} ({heard!r})")
            # a 0 for a command or control intent must mean it really is not on the menu
            if n == 0 and intent[0] == "cmd" and plain_label(intent[1], commands) in menu:
                fail(split, i, f"answer 0 but {intent[1]} is on the menu ({heard!r})")
            if n == 0 and intent[0] == "ctl" and cat not in ("control_on_short",) and any(t.endswith(" " + intent[2]) for t in menu):
                fail(split, i, f"answer 0 but {intent[2]!r} is on the menu ({heard!r})")
        top = answers.most_common(3)
        report[split] = {"examples": len(rows), "answers_top": top, "zero_share": answers[0] / max(1, sum(answers.values())),
                         "scroll_up_vs_down": dict(directions), "longest_prompt_chars": longest,
                         "longest_prompt_tokens_estimate": longest // 3}
    overlap = users["train"] & users["valid"]
    if overlap:
        problems.append(f"{len(overlap)} prompts are in both train and valid")
    print(json.dumps(report, indent=1))
    print(f"{CHECKS} examples checked")
    if problems:
        print(f"{len(problems)} problems:")
        for p in problems[:40]:
            print("  ", p)
        sys.exit(1)
    print("all checks passed")


if __name__ == "__main__":
    main()
