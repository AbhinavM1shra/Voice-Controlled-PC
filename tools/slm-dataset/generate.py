#!/usr/bin/env python3
"""
Builds the Block 6b fine-tuning set: chat examples whose prompts are exactly what
SlmEscalation sends (system + user, see slm_prompt.py) and whose answer is one menu number,
or 0; plus a smaller set for the app-name question (SlmPrompt.AppSystem).

    python generate.py                  # writes out/ (train, valid, stats, samples)
    python generate.py --selftest       # checks the prompt port against the C# tests
    python generate.py --train 10000 --valid 1200 --seed 7

Reads ../../data/commands.yaml and ../../data/understand.yaml (the live menu and settings),
../../data/suite.yaml and bench.yaml (kept out: they are the test set), and the files here:
screens.yaml and phrases/*.yaml. Re-run it whenever commands.yaml, the menu or the prompt
changes, or the numbers in the dataset no longer match the app.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import random
import re
import sys
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path

import yaml

import slm_prompt as sp

HERE = Path(__file__).resolve().parent

# ---- Category mix (share of the pick examples; the app-name question is extra) ------------
# Each category also says which question it is asked as:
#   "short" = the commands-alone menu (asked first), "full" = the whole menu, "either" = 50/50.
CATEGORIES = {
    # the answer is a menu item
    "scroll":            (0.075, "either"),
    "amount":            (0.020, "either"),
    "self_correction":   (0.015, "either"),
    "window_app":        (0.090, "either"),
    "field_edit":        (0.070, "either"),
    "lists":             (0.030, "either"),
    "captions_changes":  (0.020, "either"),
    "control":           (0.200, "full"),
    "follow_up":         (0.025, "either"),
    # the answer is 0
    "talk":              (0.090, "either"),
    "room":              (0.030, "either"),
    "filler":            (0.030, "either"),
    "question":          (0.020, "either"),
    "cant_do":           (0.045, "either"),
    "assistant":         (0.015, "either"),
    "other_app":         (0.025, "either"),
    "multi_step":        (0.025, "either"),
    "vague":             (0.015, "either"),
    "control_on_short":  (0.050, "short"),
    "missing":           (0.030, "either"),
}
APP_NAME_SHARE = 0.04       # app-name examples, as a share of the total
SHUFFLE_SHARE = 0.20        # menus shuffled (within the commands group and the controls group)
VALID_PHRASE_PCT = 15       # % of phrasings kept for validation only

# Equivalent plain commands: when one is on the menu, it wins over the control.
EQUIVALENT = {
    "back": "go_back", "go back": "go_back", "back (alt+left arrow)": "go_back",
    "close": "close_window", "minimize": "minimize_window",
    "undo": "undo", "copy": "copy", "copy (ctrl+c)": "copy", "paste": "paste", "paste (ctrl+v)": "paste",
}
# What each control intent may become, first item on the menu wins.
INTENT_CHAIN = {
    "activate": ["invoke", "toggle", "expand", "focus"],
    "toggle": ["toggle", "invoke"],
    "expand": ["expand", "invoke"],
    "collapse": ["collapse"],
    "focus": ["focus"],
}
PAT = {"i": "invoke", "t": "toggle", "x": "expand_collapse", "v": "value", "s": "scroll",
       "sel": "selection_item", "w": "window"}
ITEM_TYPES = {"TabItem", "ListItem", "TreeItem", "Hyperlink", "Row", "DataItem", "RadioButton", "Group"}
FIELD_TYPES = {"Edit", "Document", "ComboBox", "Text"}

# ---- Speech variation --------------------------------------------------------------------
PREFIXES = ["please", "can you", "could you", "could you please", "would you", "will you", "kindly",
            "i want to", "i'd like to", "just", "okay", "okay now", "now", "hey", "do one thing",
            "quickly", "can you please", "please can you", "i need to", "go ahead and", "ok so"]
SUFFIXES = ["please", "for me", "now", "only", "na", "quickly", "right now", "thanks", "if you can"]
# A phrase that already starts like this gets no politeness prefix ("can you can you open...").
ALREADY_POLITE = ("please", "can", "could", "would", "will", "kindly", "i ", "i'", "id ", "let", "just",
                  "go ahead", "okay", "ok ", "hey", "do one thing", "quickly", "now",
                  # questions and bare noun phrases do not take "please"-style openers either
                  "what", "who", "where", "how", "the ", "a ", "my ", "this", "that", "same", "one ")
# Control names that start with a verb ("Open a new tab", "Add device") read badly inside
# "open the ... menu" or "show me ...": only the button templates and their own phrases.
VERB_FIRST = {"open", "add", "show", "start", "go", "close", "create", "view", "enable", "turn", "keep",
              "split", "share", "send", "run", "kill", "hide", "mark", "find", "search", "toggle", "move",
              "maximize", "minimize", "collapse", "expand", "give", "check", "connect", "pin"}
FILLERS = ["um", "uh", "hmm", "uh so", "umm", "er"]
# Mistakes a speech recognizer plausibly makes on these words (kept mild: wrong words that
# change the meaning would teach the model to guess).
SOUNDS_LIKE = {
    "scroll": ["scrawl", "scroll"], "bold": ["bowled"], "send": ["sand"], "tab": ["tap"],
    "window": ["windows"], "minimise": ["minimize"], "minimize": ["minimise"], "close": ["clothes"],
    "paste": ["paced"], "undo": ["undue"], "previous": ["previews"], "settings": ["setting"],
    "captions": ["caption"], "lyrics": ["lyric"], "little": ["littel"], "bit": ["bet"],
    "indent": ["in dent"], "bullet": ["bullet"], "subtitles": ["sub titles"], "refresh": ["re fresh"],
    "mute": ["mute"], "unmute": ["un mute"], "whatsapp": ["whats app"], "notepad": ["note pad"],
}
# Words too generic to stand for a control on their own ("click on right").
GENERIC_WORDS = {"right", "left", "more", "new", "next", "previous", "back", "open", "close", "view", "text",
                 "file", "files", "options", "option", "button", "settings", "search", "start", "show", "item",
                 "items", "page", "panel", "down", "after", "before", "other", "first", "last", "today",
                 "don't", "dont", "cancel", "save"}
CAPTION_BUTTONS = {"Minimize", "Maximize", "Restore", "Restore Down", "Close"}
# A save prompt's buttons: answered once, never "again".
PROMPT_BUTTONS = {"Save", "Don't Save", "Don't save", "Cancel"}
SMALL_WORDS = {"a", "the", "to", "it", "this", "my", "on", "of"}
NUM_WORDS = ["two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "fifteen", "twenty"]


def is_valid_phrase(text: str) -> bool:
    """Stable split of phrasings: about VALID_PHRASE_PCT % go to validation only."""
    return int(hashlib.md5(text.encode()).hexdigest(), 16) % 100 < VALID_PHRASE_PCT


def pool(items, split):
    keep = [x for x in items if is_valid_phrase(x if isinstance(x, str) else json.dumps(x, sort_keys=True)) == (split == "valid")]
    return keep or list(items)


# ---- Screens -----------------------------------------------------------------------------

@dataclass
class ControlSpec:
    zone: str
    type: str
    name: str
    patterns: list[str]
    enabled: bool
    alias: list[str] = field(default_factory=list)
    say: dict[str, list[str]] = field(default_factory=dict)


@dataclass
class ScreenSpec:
    app: str
    process: str
    title: str
    field: str | None
    kind: str | None
    controls: list[ControlSpec]
    holdout: bool


def parse_control(entry) -> ControlSpec:
    line, alias, say = (entry, [], {}) if isinstance(entry, str) else (entry["c"], entry.get("alias") or [], entry.get("say") or {})
    parts = [p.strip() for p in line.split(" | ")]
    zone, ctype, name, pats = parts[:4]
    enabled = not (len(parts) > 4 and parts[4] == "off")
    return ControlSpec(zone, ctype, name, [PAT[p.strip()] for p in pats.split(",")], enabled, alias, say)


def load_screens(path: Path) -> list[ScreenSpec]:
    out = []
    for app in yaml.safe_load(path.read_text(encoding="utf-8"))["apps"]:
        for s in app["screens"]:
            out.append(ScreenSpec(app["app"], app["process"], s["title"], s.get("field"), s.get("kind"),
                                  [parse_control(c) for c in s["controls"]], bool(app.get("holdout"))))
    return out


ZONES = {  # x, y, row step, fixed width (None = from the name), height, direction
    "title": (260, 4, 0, None, 28, "x"), "menu": (10, 40, 0, None, 30, "x"), "bar": (10, 76, 48, None, 44, "x"),
    "bar2": (10, 128, 48, None, 44, "x"), "left": (8, 180, 34, 240, 30, "y"), "main": (280, 200, 48, None, 40, "x"),
    "right": (1500, 180, 38, 400, 32, "y"), "bottom": (10, 1000, 0, None, 28, "x"),
}


def make_screen(spec: ScreenSpec, field_focused: bool, list_state: str) -> sp.Screen:
    controls = [sp.Control("c1", spec.title, "Window", [0, 0, 1920, 1040], ["window"])]
    cursor = {z: [v[0], v[1]] for z, v in ZONES.items()}
    for i, c in enumerate(spec.controls, start=2):
        x0, y0, step, width, h, direction = ZONES[c.zone]
        if c.type in ("Document",) or (c.type == "Edit" and c.name == spec.field and c.zone == "main"):
            rect = [280, 220, 1180, 740]
        else:
            w = width or min(len(c.name) * 7 + 24, 600)
            x, y = cursor[c.zone]
            if direction == "x" and x + w > 1900:
                x, y = x0, y + max(step, h + 4)
            rect = [x, y, w, h]
            if direction == "x":
                cursor[c.zone] = [x + w + 6, y]
            else:
                cursor[c.zone] = [x, y + step]
        controls.append(sp.Control(f"c{i}", c.name, c.type, rect, c.patterns, c.enabled))
    focused = field_focused and spec.field is not None
    ftype = next((c.type for c in spec.controls if c.name == spec.field), None) if focused else None
    return sp.Screen(spec.process, spec.app, spec.title,
                     spec.field if focused else None, ftype, spec.kind if focused else None, False,
                     list_state if focused else "none", controls)


# ---- Spoken forms of control names ---------------------------------------------------------

def spoken(name: str) -> str | None:
    """How people say a control's name, or None when nobody would say it as is."""
    n = re.sub(r"\s*\([^)]*\)", "", name)          # "Bold (Ctrl+B)" -> "Bold"
    n = n.split(";")[0].strip()
    if not n or "," in n or len(n.split()) > 4 or re.search(r"[0-9:/\\>&\"]", n):
        return None
    return n.lower()


def article_fix(text: str) -> str:
    text = re.sub(r"\bthe (the|my|a|an|your) ", r"\1 ", text)
    return re.sub(r"\s+", " ", text).strip()


# ---- The data ------------------------------------------------------------------------------

@dataclass
class Data:
    commands: dict
    controls: dict
    negatives: dict
    apps: list
    screens: list[ScreenSpec]
    exclude: set[str]


def load_data(repo: Path) -> Data:
    ph = HERE / "phrases"
    exclude = set()
    for f in ("suite.yaml", "bench.yaml"):
        p = repo / "data" / f
        if p.exists():
            for row in yaml.safe_load(p.read_text(encoding="utf-8")) or []:
                if isinstance(row, dict) and row.get("say"):
                    for part in str(row["say"]).split(" / "):
                        exclude.add(sp.heard_text(part))
                    exclude.add(sp.heard_text(str(row["say"]).replace(" / ", " ")))
    return Data(
        yaml.safe_load((ph / "commands.yaml").read_text(encoding="utf-8")),
        yaml.safe_load((ph / "controls.yaml").read_text(encoding="utf-8")),
        yaml.safe_load((ph / "negatives.yaml").read_text(encoding="utf-8")),
        yaml.safe_load((ph / "apps.yaml").read_text(encoding="utf-8"))["apps"],
        load_screens(HERE / "screens.yaml"),
        exclude,
    )


# ---- Intents and labels ---------------------------------------------------------------------
# ("cmd", id) | ("ctl", kind, control name) | ("none",)

def find_items(menu, action, control_name):
    return [it for it in menu if it.control is not None and it.control.name == control_name
            and it.command.action == action]


def label_for(intent, menu, alt_controls=()) -> int | None:
    """The menu number for an intent, 0 when nothing on the menu fits, None when unclear (skip)."""
    if intent[0] == "none":
        return 0
    if intent[0] == "cmd":
        hit = [it for it in menu if it.control is None and it.command.id == intent[1]]
        if hit:
            return hit[0].number
        for name in alt_controls:
            items = [it for it in menu if it.control is not None and it.control.name.lower() == name.lower()
                     and it.command.action == "invoke"]
            if len(items) == 1:
                return items[0].number
            if len(items) > 1:
                return None
        return 0
    _, kind, cname = intent
    eq = EQUIVALENT.get(cname.lower())
    if eq:
        hit = [it for it in menu if it.control is None and it.command.id == eq]
        if hit:
            return hit[0].number
    for action in INTENT_CHAIN[kind]:
        items = find_items(menu, action, cname)
        if len(items) == 1:
            return items[0].number
        if len(items) > 1:
            return None  # two controls with this name: either could be meant
    return 0


# ---- Generator ------------------------------------------------------------------------------

class Generator:
    def __init__(self, data: Data, prompt: sp.Prompt, settings: sp.SlmSettings, rng: random.Random):
        self.d, self.prompt, self.settings, self.rng = data, prompt, settings, rng
        self.known_apps = {a.lower() for a in settings.known_apps}

    # -- speech variation
    def vary(self, text: str, strength: float = 1.0, polite: bool = True) -> str:
        r = self.rng
        words = text.split()
        if r.random() < 0.10 * strength and words:
            idx = [i for i, w in enumerate(words) if w in SOUNDS_LIKE]
            if idx:
                i = r.choice(idx)
                words[i] = r.choice(SOUNDS_LIKE[words[i]])
            else:
                small = [i for i, w in enumerate(words) if w in SMALL_WORDS]
                if small and len(words) > 2:
                    del words[r.choice(small)]
        if r.random() < 0.03 * strength and words and len(words[0]) <= 6:
            words.insert(0, words[0])  # a stammered start ("scroll scroll down")
        text = " ".join(words)
        if polite and r.random() < 0.25 * strength and not text.startswith(ALREADY_POLITE):
            text = f"{r.choice(PREFIXES)} {text}"
        if polite and r.random() < 0.12 * strength:
            text = f"{text} {r.choice(SUFFIXES)}"
        if r.random() < 0.08 * strength:
            text = f"{r.choice(FILLERS)} {text}"
        return text

    # -- screens
    def pick_screen(self, split: str, need=None, field_p=0.3, list_p=0.0):
        r = self.rng
        specs = [s for s in self.d.screens if (not s.holdout) or split == "valid"]
        if split == "valid":
            holdout = [s for s in specs if s.holdout]
            if holdout and r.random() < 0.35:
                specs = holdout
        for _ in range(50):
            spec = r.choice(specs)
            if need and not need(spec):
                continue
            focused = spec.field is not None and r.random() < field_p
            ls = "none"
            if focused and r.random() < list_p:
                ls = r.choice(["bullet", "numbered"])
            return spec, make_screen(spec, focused, ls)
        return None

    def usable_names(self, screen: sp.Screen) -> set[str]:
        return {c.name for c in self.prompt.usable_controls(screen)}

    def recent_for(self, screen: sp.Screen, spec: ScreenSpec) -> list[str]:
        r = self.rng
        n = r.choices([0, 1, 2, 3], [0.5, 0.25, 0.15, 0.10])[0]
        out = []
        for _ in range(n):
            kind = r.random()
            usable = [c for c in self.prompt.usable_controls(screen) if "window" not in c.patterns]
            if kind < 0.45 and usable:
                c = r.choice(usable)
                act = "invoke" if "invoke" in c.patterns else "toggle" if "toggle" in c.patterns else "focus"
                out.append(f"{act} {c.name}")
            elif kind < 0.7:
                out.append(f"scroll {screen.title}")
            elif kind < 0.8:
                out.append(f"go_back {screen.title}")
            elif kind < 0.9:
                out.append(r.choice(["open_app", "switch_app", "set_mode"]))
            elif screen.field_name:
                out.append(f"{r.choice(['type_text', 'copy', 'paste', 'undo', 'new_line'])} {screen.field_name}")
        return out

    # -- control phrasings for one control of a screen spec
    def control_phrases(self, c: ControlSpec, spec: ScreenSpec, split: str, kinds=None):
        """[(text, kind)] for this control: its own `say` phrases, then templates on its spoken name."""
        r = self.rng
        out = []
        for kind, phrases in c.say.items():
            out += [(p, kind) for p in pool(phrases, split)]
        names = []
        sp_name = spoken(c.name)
        same_spoken = sum(1 for o in spec.controls if spoken(o.name) == sp_name or o.name == c.name) > 1
        if sp_name and not same_spoken:
            names.append(sp_name)
            words = sp_name.split()
            if len(words) > 1:
                others = {w for o in spec.controls if o is not c for w in (spoken(o.name) or "").split()}
                for w in (words[0], words[-1]):
                    if len(w) >= 5 and w not in GENERIC_WORDS and w not in others \
                            and all(sp.similarity(w, o) < 0.75 for o in others):
                        names.append(w)
        if not same_spoken:
            names += [a.lower() for a in c.alias]
        if not names and not out:
            return []
        t = self.d.controls
        groups = []
        if "invoke" in c.patterns:
            if c.type in ITEM_TYPES:
                groups.append((t["activate"]["item"], "activate"))
                if c.type == "TabItem":
                    groups.append((t["activate"]["tab"], "activate"))
                if c.type == "Hyperlink":
                    groups.append((t["activate"]["link"], "activate"))
            else:
                groups.append((t["activate"]["button"], "activate"))
        if "toggle" in c.patterns:
            groups.append((t["toggle"], "toggle"))
            if "invoke" not in c.patterns:
                groups.append((t["activate"]["button"], "activate"))
        if "expand_collapse" in c.patterns:
            folder = c.type == "TreeItem"
            groups.append((t["expand"]["folder" if folder else "default"], "expand"))
            groups.append((t["collapse"]["folder" if folder else "default"], "collapse"))
        if "selection_item" in c.patterns and "invoke" not in c.patterns:
            groups.append((t["activate"]["item"], "activate"))
            if c.type == "TabItem":
                groups.append((t["activate"]["tab"], "activate"))
            if c.type == "TreeItem":
                groups.append((t["activate"]["folder"], "activate"))
        if "value" in c.patterns and c.type in FIELD_TYPES | {"Slider"}:
            groups.append((t["focus"]["slider" if c.type == "Slider" else "field"], "focus"))
        verb_first = bool(sp_name) and sp_name.split()[0] in VERB_FIRST
        button_templates = t["activate"]["button"]
        for templates, kind in groups:
            if verb_first and templates is not button_templates:
                continue
            for tmpl in pool(templates, split):
                for n in names:
                    out.append((article_fix(tmpl.replace("{n}", n)), kind))
        if kinds:
            out = [o for o in out if o[1] in kinds]
        return out

    # -- one example of a category
    def example(self, cat: str, split: str):
        r = self.rng
        fn = getattr(self, f"cat_{cat}")
        for _ in range(40):
            got = fn(split)
            if got is None:
                continue
            spec, screen, utter, intent, extra = got
            policy = CATEGORIES[cat][1]
            menu = self.prompt.menu(screen)
            shuffled = r.random() < SHUFFLE_SHARE
            if shuffled:
                plain = [it for it in menu if it.control is None]
                ctls = [it for it in menu if it.control is not None]
                r.shuffle(plain)
                r.shuffle(ctls)
                menu = [sp.MenuItem(i + 1, it.label, it.command, it.control) for i, it in enumerate(plain + ctls)]
            n_cmd = sum(1 for it in menu if it.control is None)
            has_short = 0 < n_cmd < len(menu)
            if policy == "short" or (policy == "either" and has_short and r.random() < 0.5):
                if not has_short:
                    continue
                menu, question = menu[:n_cmd], "short"
            else:
                question = "full" if has_short else "only"
            label = label_for(intent, menu, extra.get("alt", ()))
            if label is None:
                continue
            if extra.get("expect_zero") and label != 0:
                continue
            if extra.get("expect_item") and label == 0:
                continue
            heard = sp.heard_text(extra.get("raw") or self.vary(utter, extra.get("vary", 1.0), extra.get("polite", True)))
            if not heard or heard in self.d.exclude:
                continue
            recent = extra.get("recent") or self.recent_for(screen, spec)
            user = self.prompt.user(heard, menu, screen, recent)
            return {
                "messages": [{"role": "system", "content": sp.SYSTEM}, {"role": "user", "content": user},
                             {"role": "assistant", "content": str(label)}],
                "meta": {"category": cat, "intent": list(intent), "app": spec.app, "question": question, "shuffled": shuffled,
                         "field": screen.field_kind or "none", "list": screen.list_state, "heard": heard,
                         "label": label, "label_text": menu[label - 1].label if label else "0",
                         "menu_items": len(menu),
                         "prefilter": sp.passes_prefilter(heard, screen, self.settings.action_words,
                                                          self.settings.control_word_similarity)},
            }
        return None

    # -- the answer is a menu item --------------------------------------------------------
    def cat_scroll(self, split):
        r = self.rng
        sc = self.d.commands["scroll"]
        d = r.choice(["up", "down"])
        if r.random() < 0.7:
            text = r.choice(pool(sc["templates"], split)).replace("{d}", d)
        else:
            pair = r.choice(pool(sc["pairs"], split))
            text = pair[0] if d == "up" else pair[1]
        spec, screen = self.pick_screen(split, field_p=0.3)
        return spec, screen, text, ("cmd", f"scroll_{d}"), {"expect_item": True}

    def cat_amount(self, split):
        r = self.rng
        d = r.choice(["up", "down"])
        n = str(r.randint(2, 20)) if r.random() < 0.5 else r.choice(NUM_WORDS)
        text = r.choice(pool(self.d.commands["amounts"], split)).replace("{d}", d).replace("{n}", n)
        spec, screen = self.pick_screen(split)
        return spec, screen, text, ("cmd", f"scroll_{d}"), {"expect_item": True}

    def cat_self_correction(self, split):
        r = self.rng
        sc = self.d.commands["self_corrections"]
        first, target = r.choice(pool(sc["pairs"], split))
        text = f"{first} {r.choice(sc['markers'])} {r.choice(sc['target_words'][target])}"
        field_needed = target in ("paste", "copy", "list_outdent", "list_indent", "previous_field", "next_field")
        list_needed = target in ("list_outdent", "list_indent")
        spec, screen = self.pick_screen(split, need=(lambda s: s.field) if field_needed else None,
                                        field_p=1.0 if field_needed else 0.3, list_p=1.0 if list_needed else 0.0)
        alt = self.d.commands.get(target, {}).get("alt", []) if isinstance(self.d.commands.get(target), dict) else []
        return spec, screen, text, ("cmd", target), {"expect_item": True, "alt": alt, "vary": 0.4}

    def app_phrase(self, split, which):
        r = self.rng
        app = r.choice(self.d.apps)
        said = r.choice(app["say"])
        templates = list(self.d.commands[which])
        if which == "open_app" and app["name"].lower() not in self.known_apps:
            templates += ["open {app}", "launch {app}"]  # the grammar only knows its fixed list
        if which == "switch_app" and app["name"].lower() not in self.known_apps:
            templates += ["switch to {app}"]
        return app, said, r.choice(pool(templates, split)).replace("{app}", said)

    def cat_window_app(self, split):
        r = self.rng
        cid = r.choices(["open_app", "switch_app", "close_window", "minimize_window", "go_back"],
                        [0.25, 0.2, 0.2, 0.15, 0.2])[0]
        spec, screen = self.pick_screen(split)
        if cid in ("open_app", "switch_app"):
            app, said, text = self.app_phrase(split, cid)
            names = {spoken(c.name) for c in spec.controls}
            if said in names or app["name"].lower() in names or app["name"] == spec.app:
                return None
        else:
            text = r.choice(pool(self.d.commands[cid], split))
        return spec, screen, text, ("cmd", cid), {"expect_item": True}

    def field_cmd(self, split, ids, list_p=0.0, field_p=0.85):
        r = self.rng
        cid = r.choice(ids)
        entry = self.d.commands[cid]
        text = r.choice(pool(entry["phrases"], split))
        spec, screen = self.pick_screen(split, need=lambda s: s.field is not None, field_p=field_p, list_p=list_p)
        return spec, screen, text, ("cmd", cid), {"alt": entry.get("alt", [])}

    def cat_field_edit(self, split):
        return self.field_cmd(split, ["next_field", "previous_field", "select_that", "select_all", "delete_that",
                                      "copy", "paste", "undo", "restore_that", "new_paragraph", "new_line"])

    def cat_lists(self, split):
        r = self.rng
        start = r.random() < 0.35
        ids = ["list_start_bullet", "list_start_numbered"] if start else ["list_next", "list_indent", "list_outdent", "list_end"]
        # starting a list: mostly outside one; the rest: mostly inside one (else not on the menu: 0)
        return self.field_cmd(split, ids, list_p=0.1 if start else 0.8, field_p=0.9)

    def cat_captions_changes(self, split):
        r = self.rng
        cid = r.choice(["captions_on", "captions_off", "show_changes"])
        text = r.choice(pool(self.d.commands[cid], split))
        spec, screen = self.pick_screen(
            split, need=lambda s: not any(w in c.name.lower() for c in s.controls for w in ("caption", "subtitle")))
        return spec, screen, text, ("cmd", cid), {"expect_item": True}

    def cat_control(self, split):
        r = self.rng
        spec, screen = self.pick_screen(split, field_p=0.25)
        usable = self.usable_names(screen)
        options = []
        for c in spec.controls:
            if c.enabled and c.name in usable and sum(1 for o in spec.controls if o.name == c.name) == 1:
                options += [(t, k, c) for t, k in self.control_phrases(c, spec, split)]
        if not options:
            return None
        # controls with their own phrasings come up more often: they are the natural requests
        weights = [3.0 if t in sum(c.say.values(), []) else 1.0 for t, k, c in options]
        text, kind, c = r.choices(options, weights)[0]
        return spec, screen, text, ("ctl", kind, c.name), {"expect_item": True}

    def cat_follow_up(self, split):
        r = self.rng
        fu = self.d.commands["follow_ups"]
        spec, screen = self.pick_screen(split, field_p=0.3)
        if r.random() < 0.3:  # after a scroll: the direction is not in RECENT COMMANDS, so 0
            recent = self.recent_for(screen, spec)[-2:] + [f"scroll {screen.title}"]
            text = r.choice(pool(fu["scroll_more"] + fu["repeat"], split))
            return spec, screen, text, ("none",), {"recent": recent, "polite": False}
        usable = [c for c in self.prompt.usable_controls(screen)
                  if "window" not in c.patterns and c.name not in CAPTION_BUTTONS and c.name not in PROMPT_BUTTONS
                  and sum(1 for o in screen.controls if o.name == c.name) == 1]
        choice = r.random()
        if choice < 0.75 and usable:
            c = r.choice(usable)
            act, kind = ("invoke", "activate") if "invoke" in c.patterns else ("toggle", "toggle") if "toggle" in c.patterns \
                else ("expand", "expand") if "expand_collapse" in c.patterns else ("focus", "focus")
            last, intent = f"{act} {c.name}", ("ctl", kind, c.name)
        else:
            last, intent = f"go_back {screen.title}", ("cmd", "go_back")
        recent = self.recent_for(screen, spec)[-2:] + [last]
        text = r.choice(pool(fu["repeat"], split))
        return spec, screen, text, intent, {"recent": recent, "polite": False, "expect_item": True}

    # -- the answer is 0 ---------------------------------------------------------------------
    def negative(self, split, group, polite=False, vary=0.6):
        r = self.rng
        entry = r.choice(pool(self.d.negatives[group], split))
        text, unless = (entry, []) if isinstance(entry, str) else (entry["p"], entry.get("unless") or [])

        def ok(spec):
            names = [c.name.lower() for c in spec.controls if c.enabled]
            for u in unless:
                if u.startswith("="):
                    if u[1:] in names:
                        return False
                elif any(u in n for n in names):
                    return False
            return True
        got = self.pick_screen(split, need=ok)
        if got is None:
            return None
        spec, screen = got
        return spec, screen, text, ("none",), {"polite": polite, "vary": vary}

    def cat_talk(self, split):
        return self.negative(split, "talk", vary=0.3)

    def cat_room(self, split):
        return self.negative(split, "room", vary=0.3)

    def cat_filler(self, split):
        return self.negative(split, "filler", vary=0.0)

    def cat_question(self, split):
        return self.negative(split, "question", vary=0.3)

    def cat_cant_do(self, split):
        return self.negative(split, "cant_do", polite=True, vary=0.8)

    def cat_assistant(self, split):
        return self.negative(split, "assistant", polite=True, vary=0.5)

    def cat_multi_step(self, split):
        return self.negative(split, "multi_step", polite=True, vary=0.5)

    def cat_vague(self, split):
        return self.negative(split, "vague", polite=True, vary=0.3)

    def cat_other_app(self, split):
        """A request for this screen's control, or another app's, with another app named: 0."""
        r = self.rng
        spec, screen = self.pick_screen(split)
        apps = [a for a in self.d.apps if a["name"].lower() != spec.app.lower()]
        app = r.choice(apps)
        if r.random() < 0.6:
            source = spec
        else:
            source = r.choice([s for s in self.d.screens if s.app != spec.app and (not s.holdout or split == "valid")])
        opts = [t for c in source.controls if c.enabled for t, k in self.control_phrases(c, source, split)]
        if not opts:
            return None
        text = f"{r.choice(opts)} {r.choice(['on', 'in'])} {r.choice(app['say'])}"
        return spec, screen, text, ("none",), {"polite": True, "vary": 0.4}

    def cat_control_on_short(self, split):
        """A control request asked on the commands-alone menu: 0 means 'ask again with the full menu'."""
        got = self.cat_control(split)
        if got is None:
            return None
        spec, screen, text, intent, extra = got
        return spec, screen, text, intent, {"expect_zero": True}

    def cat_missing(self, split):
        """A request for a control that is not on this screen: 0."""
        r = self.rng
        spec, screen = self.pick_screen(split)
        here = {spoken(c.name) for c in spec.controls} | {c.name.lower() for c in spec.controls} \
            | {a.lower() for c in spec.controls for a in c.alias}
        here_words = {w for n in here if n for w in sp.norm_parts(n) if len(w) >= 4} - GENERIC_WORDS
        source = r.choice([s for s in self.d.screens if s.app != spec.app and (not s.holdout or split == "valid")])
        opts = []
        for c in source.controls:
            if not c.enabled or spoken(c.name) in here or c.name.lower() in here or c.name.lower() in EQUIVALENT:
                continue
            if any(a.lower() in here for a in c.alias):
                continue
            opts += [t for t, k in self.control_phrases(c, source, split)]
        if not opts:
            return None
        text = r.choice(opts)
        # the words must not name anything on this screen either ("the message box" vs Message body)
        if any(w in here_words for w in sp.norm_parts(text)):
            return None
        return spec, screen, text, ("none",), {"polite": True, "vary": 0.5}

    # -- the app-name question ----------------------------------------------------------------
    def app_name_example(self, split):
        r = self.rng
        which = r.choice(["open_app", "switch_app"])
        app, said, text = self.app_phrase(split, which)
        heard = sp.heard_text(self.vary(text, 0.5))
        if heard in self.d.exclude:
            return None
        return {
            "messages": [{"role": "system", "content": sp.APP_SYSTEM}, {"role": "user", "content": sp.Prompt.app_user(heard)},
                         {"role": "assistant", "content": app["name"]}],
            "meta": {"category": "app_name", "app": "", "question": "app_name", "shuffled": False, "field": "",
                     "list": "", "heard": heard, "label": app["name"], "label_text": app["name"], "menu_items": 0,
                     "prefilter": True},
        }


def build(gen: Generator, total: int, split: str) -> list[dict]:
    rng = gen.rng
    n_app = round(total * APP_NAME_SHARE)
    n_pick = total - n_app
    weights = {c: w for c, (w, _) in CATEGORIES.items()}
    s = sum(weights.values())
    counts = {c: round(n_pick * w / s) for c, w in weights.items()}
    out, seen = [], set()
    for cat, n in counts.items():
        made, tries = 0, 0
        while made < n and tries < n * 30:
            tries += 1
            ex = gen.example(cat, split)
            if ex is None:
                continue
            key = (ex["messages"][1]["content"], ex["messages"][2]["content"])
            if key in seen:
                continue
            seen.add(key)
            out.append(ex)
            made += 1
        if made < n:
            print(f"  {split}: {cat} made {made} of {n}", file=sys.stderr)
    made, tries = 0, 0
    while made < n_app and tries < n_app * 30:
        tries += 1
        ex = gen.app_name_example(split)
        if ex is None:
            continue
        key = (ex["messages"][1]["content"], ex["messages"][2]["content"])
        if key in seen:
            continue
        seen.add(key)
        out.append(ex)
        made += 1
    rng.shuffle(out)
    return out


def write_split(out_dir: Path, name: str, rows: list[dict]):
    with (out_dir / f"{name}.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for row in rows:
            f.write(json.dumps({"messages": row["messages"]}, ensure_ascii=False) + "\n")
    with (out_dir / f"{name}.meta.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for row in rows:
            f.write(json.dumps(row["meta"], ensure_ascii=False) + "\n")


def stats(rows: list[dict]) -> dict:
    metas = [r["meta"] for r in rows]
    picks = [m for m in metas if m["category"] != "app_name"]
    return {
        "examples": len(rows),
        "app_name": len(metas) - len(picks),
        "answer_0": sum(1 for m in picks if m["label"] == 0),
        "by_category": Counter(m["category"] for m in metas),
        "by_app": Counter(m["app"] for m in picks),
        "by_question": Counter(m["question"] for m in picks),
        "by_field": Counter(m["field"] for m in picks),
        "by_list": Counter(m["list"] for m in picks),
        "shuffled": sum(1 for m in picks if m["shuffled"]),
        "prefilter_pass": sum(1 for m in picks if m["prefilter"]),
        "menu_items": (min(m["menu_items"] for m in picks), max(m["menu_items"] for m in picks)) if picks else (0, 0),
        "answer_numbers": Counter(m["label"] for m in picks),
        "user_chars": sum(len(r["messages"][1]["content"]) for r in rows) // max(1, len(rows)),
    }


def write_report(out_dir: Path, st: dict[str, dict], rows: dict[str, list[dict]]):
    lines = ["# Block 6b dataset: what was generated", ""]
    for split, s in st.items():
        picks = s["examples"] - s["app_name"]
        lines += [f"## {split}", "",
                  f"- {s['examples']} examples: {picks} menu picks, {s['app_name']} app-name answers",
                  f"- answer 0: {s['answer_0']} of {picks} picks ({100 * s['answer_0'] / max(1, picks):.0f}%)",
                  f"- question: " + ", ".join(f"{k} {v}" for k, v in sorted(s["by_question"].items())),
                  f"- shuffled menus: {s['shuffled']}; menu length {s['menu_items'][0]}-{s['menu_items'][1]} items",
                  f"- text field: " + ", ".join(f"{k} {v}" for k, v in sorted(s["by_field"].items())),
                  f"- list state: " + ", ".join(f"{k} {v}" for k, v in sorted(s["by_list"].items())),
                  f"- would pass today's pre-filter: {s['prefilter_pass']} of {picks}",
                  f"- average user prompt: {s['user_chars']} characters", "",
                  "| category | examples |", "| --- | --- |"]
        lines += [f"| {k} | {v} |" for k, v in sorted(s["by_category"].items(), key=lambda kv: -kv[1])]
        lines += ["", "| app | examples |", "| --- | --- |"]
        lines += [f"| {k} | {v} |" for k, v in sorted(s["by_app"].items(), key=lambda kv: -kv[1])]
        lines.append("")
    (out_dir / "stats.md").write_text("\n".join(lines), encoding="utf-8")

    # readable samples: a few per category, from train
    by_cat = defaultdict(list)
    for r in rows["train"]:
        by_cat[r["meta"]["category"]].append(r)
    sample = ["# Samples (train)", "", "Heard -> answer, with the menu item it means. One full prompt at the end.", ""]
    for cat in sorted(by_cat):
        sample += [f"## {cat}", ""]
        for r in by_cat[cat][:8]:
            m = r["meta"]
            sample.append(f"- [{m['app']}, {m['question']}, field {m['field']}] \"{m['heard']}\" -> "
                          f"{r['messages'][2]['content']} ({m['label_text']})")
        sample.append("")
    first = next(r for r in rows["train"] if r["meta"]["category"] == "scroll")
    sample += ["## One whole example", "", "```text", "SYSTEM:", first["messages"][0]["content"], "", "USER:",
               first["messages"][1]["content"], "ASSISTANT:", first["messages"][2]["content"], "```", ""]
    (out_dir / "samples.md").write_text("\n".join(sample), encoding="utf-8")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--repo", type=Path, default=HERE.parent.parent, help="the repo root (has data/commands.yaml)")
    ap.add_argument("--out", type=Path, default=HERE / "out")
    ap.add_argument("--train", type=int, default=10000)
    ap.add_argument("--valid", type=int, default=1200)
    ap.add_argument("--seed", type=int, default=7)
    ap.add_argument("--selftest", action="store_true")
    args = ap.parse_args()

    commands = sp.load_commands(args.repo / "data" / "commands.yaml")
    settings = sp.load_settings(args.repo / "data" / "understand.yaml")
    prompt = sp.Prompt(sp.ActionCatalog(commands), settings.menu_exclude, settings.max_controls)
    errors = sp.selftest(prompt)
    if errors:
        print("The prompt port no longer matches the C# (fix slm_prompt.py first):", *errors, sep="\n  ")
        sys.exit(1)
    if args.selftest:
        print("selftest ok")
        return

    data = load_data(args.repo)
    args.out.mkdir(parents=True, exist_ok=True)
    rows = {}
    for split, n, seed in (("train", args.train, args.seed), ("valid", args.valid, args.seed + 1)):
        gen = Generator(data, prompt, settings, random.Random(seed))
        rows[split] = build(gen, n, split)
        write_split(args.out, split, rows[split])
    # no example in both splits
    train_keys = {r["messages"][1]["content"] for r in rows["train"]}
    rows["valid"] = [r for r in rows["valid"] if r["messages"][1]["content"] not in train_keys]
    write_split(args.out, "valid", rows["valid"])
    st = {k: stats(v) for k, v in rows.items()}
    write_report(args.out, st, rows)
    for k, s in st.items():
        print(f"{k}: {s['examples']} examples, answer 0 in {s['answer_0']}, app-name {s['app_name']}")


if __name__ == "__main__":
    main()
