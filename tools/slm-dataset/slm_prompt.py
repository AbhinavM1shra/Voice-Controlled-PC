"""
A Python port of Part 2's Block 6b prompt (src/Assistant.Understand/Assist/SlmPrompt.cs and
ActionCatalog.cs), so the training prompts are byte-for-byte what the app sends.

Keep in step with the C#: if SlmPrompt.System, the menu order or the user prompt layout
changes there, change it here and regenerate. `python generate.py --selftest` checks this port
against the menu numbers the C# tests and README pin down.
"""
from __future__ import annotations

import re
from dataclasses import dataclass, field
from pathlib import Path

import yaml

# ---- Text, copied from SlmPrompt.cs (raw string literals: no trailing newline) -------------

SYSTEM = (
    "You help a voice-control assistant for people who cannot use a mouse or keyboard.\n"
    "The user said something the command grammar did not understand. Pick what they meant\n"
    "from the numbered MENU. The user may say a menu item in other words: \"hit the send button\"\n"
    "is \"click Send\", \"go down a bit\" is \"scroll down\".\n"
    "Answer with the menu number and nothing else.\n"
    "Answer 0 if the words are not a request to the computer (talking to someone, dictating\n"
    "text, thinking aloud) or nothing on the menu fits.\n"
    "Example answers: 6 or 0"
)

APP_SYSTEM = (
    "The user asked a voice assistant to switch to or open an app. Answer with the app's name only, nothing else."
)

# ---- commands.yaml -> the catalog the menu is built from ------------------------------------

SLOTS = {"<control>": "control", "<this>": "this", "<app>": "app", "<number>": "number"}
CONTROL_PATTERN_FOR = {"invoke": "invoke", "toggle": "toggle", "expand": "expand_collapse", "collapse": "expand_collapse"}


@dataclass
class Pattern:
    text: str
    slot: str | None


@dataclass
class Command:
    id: str
    patterns: list[Pattern]
    action: str
    valid_states: set[str] | None  # None = any
    target: str                    # none | focused_field | focused_window
    only_in: str                   # normal | sleep | spelling
    args: dict
    command_mode_only: bool

    def valid_in(self, list_state: str) -> bool:
        return self.valid_states is None or list_state in self.valid_states


def parse_pattern(text: str) -> Pattern:
    slot = None
    for raw in text.split():
        if raw.startswith("<"):
            if slot is not None:
                raise ValueError(f"pattern {text!r} has more than one slot")
            slot = SLOTS[raw]
    return Pattern(text, slot)


def load_commands(path: Path) -> list[Command]:
    out = []
    for d in yaml.safe_load(path.read_text(encoding="utf-8")):
        states = d.get("valid_states") or []
        out.append(Command(
            id=d["id"],
            patterns=[parse_pattern(p) for p in d["patterns"]],
            action=d["action"],
            valid_states=None if "any" in states else set(states),
            target=d.get("target") or "none",
            only_in=d.get("only_in") or "normal",
            args={k: str(v) for k, v in (d.get("args") or {}).items()},
            command_mode_only=bool(d.get("command_mode_only", False)),
        ))
    return out


class ActionCatalog:
    """ActionCatalog.cs: the commands the model may pick, in commands.yaml order."""

    def __init__(self, commands: list[Command]):
        self.commands = [
            c for c in commands
            if c.only_in == "normal" and not c.command_mode_only and "recovery" not in c.args
            and c.action not in ("ask_user", "none", "type_text")
        ]

    @staticmethod
    def required_pattern(action: str) -> str | None:
        return CONTROL_PATTERN_FOR.get(action)


# ---- Screens ---------------------------------------------------------------------------------

@dataclass
class Control:
    id: str
    name: str
    control_type: str
    rect: list[int]
    patterns: list[str]
    enabled: bool = True


@dataclass
class Screen:
    process: str
    app: str
    title: str
    field_name: str | None          # focused field, or None (no text field focused)
    field_type: str | None
    field_kind: str | None          # rich_text | plain_text | markdown | terminal | code | other
    field_is_password: bool
    list_state: str                 # none | bullet | numbered
    controls: list[Control] = field(default_factory=list)


@dataclass
class MenuItem:
    number: int
    label: str
    command: Command
    control: Control | None


def _centre(c: Control) -> tuple[float, float]:
    return (c.rect[0] + c.rect[2] / 2.0, c.rect[1] + c.rect[3] / 2.0) if len(c.rect) == 4 else (0.0, 0.0)


def _focused_field_control_id(s: Screen) -> str | None:
    """Targets.FocusedField(screen)?.ControlId"""
    if s.field_name is None:
        return None
    c = next((c for c in s.controls if c.name == s.field_name and c.control_type == s.field_type), None) \
        or next((c for c in s.controls if c.name == s.field_name), None)
    return c.id if c else None


def _is_password(c: Control, s: Screen) -> bool:
    return (s.field_name is not None and s.field_is_password and c.name == s.field_name) \
        or "password" in c.name.lower()


class Prompt:
    """SlmPrompt.cs"""

    def __init__(self, catalog: ActionCatalog, menu_exclude: set[str], max_controls: int):
        self.catalog = catalog
        self.menu_exclude = menu_exclude
        self.max_controls = max_controls

    def usable_controls(self, s: Screen) -> list[Control]:
        focus_id = _focused_field_control_id(s)
        focus = next((c for c in s.controls if focus_id is not None and c.id == focus_id), None) \
            or next((c for c in s.controls if "window" in c.patterns), None)
        fx, fy = _centre(focus) if focus else (0.0, 0.0)
        usable = [c for c in s.controls if c.enabled and c.patterns and not _is_password(c, s)]
        usable.sort(key=lambda c: (_centre(c)[0] - fx) ** 2 + (_centre(c)[1] - fy) ** 2)  # stable, like OrderBy
        return usable[: self.max_controls]

    def menu(self, s: Screen) -> list[MenuItem]:
        controls = self.usable_controls(s)
        plain: list[MenuItem] = []
        with_controls: list[MenuItem] = []
        for cmd in self.catalog.commands:
            if cmd.id in self.menu_exclude or not cmd.valid_in(s.list_state):
                continue
            if cmd.target == "focused_field" and s.field_name is None:
                continue
            required = ActionCatalog.required_pattern(cmd.action)
            wc = next((p for p in cmd.patterns if p.slot == "control"), None)
            if wc is not None:
                for c in controls:
                    if required is None or required in c.patterns:
                        with_controls.append(MenuItem(0, wc.text.replace("<control>", c.name), cmd, c))
            if all(p.slot == "control" for p in cmd.patterns):
                continue
            p = next((p for p in cmd.patterns if p.slot is None), None) \
                or next(p for p in cmd.patterns if p.slot != "control")
            label = p.text.replace("<this>", "this").replace("<number>", "").strip()
            plain.append(MenuItem(0, label, cmd, None))
        items = plain + with_controls
        return [MenuItem(i + 1, it.label, it.command, it.control) for i, it in enumerate(items)]

    @staticmethod
    def screen_part(menu: list[MenuItem], s: Screen) -> str:
        out = [f'APP: {s.app}, window "{s.title}"\n',
               f"FOCUSED FIELD: {s.field_kind if s.field_name is not None else 'none'}\n"]
        if s.list_state != "none":
            out.append(f"LIST: {s.list_state}\n")
        out.append("MENU:\n")
        out.extend(f"{it.number}. {it.label}\n" for it in menu)
        return "".join(out)

    def user(self, heard: str, menu: list[MenuItem], s: Screen, recent: list[str]) -> str:
        return (self.screen_part(menu, s)
                + f"RECENT COMMANDS: {'none' if not recent else '; '.join(recent)}\n"
                + f'HEARD: "{heard}"\n')

    @staticmethod
    def app_user(heard: str) -> str:
        return f'HEARD: "{heard}"\n'


# ---- Heard text: Block 5's normalisation (TextNorm.Parts + Normalizer's repeat merge) --------

def norm_parts(raw: str) -> list[str]:
    out = []
    for ch in raw.lower():
        if ch in ("'", "’"):
            continue
        out.append(ch if ch.isalnum() else " ")
    return "".join(out).split()


def heard_text(raw: str, max_repeat_word_length: int = 4, max_fragment_length: int = 3) -> str:
    parts = norm_parts(raw)
    kept: list[str] = []
    k = 0
    while k < len(parts):
        tok = parts[k]
        run = 1
        while k + run < len(parts) and parts[k + run] == tok:
            run += 1
        nxt = parts[k + run] if k + run < len(parts) else None
        if nxt is not None and len(tok) <= max_fragment_length and len(nxt) > len(tok) \
                and nxt.startswith(tok) and run >= 2:
            k += run
            continue
        if run >= 2 and len(tok) <= max_repeat_word_length:
            kept.append(tok)
            k += run
            continue
        kept.extend(parts[k:k + run])
        k += run
    return " ".join(kept)


# ---- Pre-filter (SlmEscalation.PassesPreFilter), for statistics only -------------------------

def _levenshtein(a: str, b: str) -> int:
    prev = list(range(len(b) + 1))
    for i in range(1, len(a) + 1):
        cur = [i] + [0] * len(b)
        for j in range(1, len(b) + 1):
            cur[j] = min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (a[i - 1] != b[j - 1]))
        prev = cur
    return prev[len(b)]


def similarity(a: str, b: str) -> float:
    longest = max(len(a), len(b))
    return 1.0 if longest == 0 else 1 - _levenshtein(a, b) / longest


def passes_prefilter(heard: str, s: Screen, action_words: set[str], threshold: float) -> bool:
    words = norm_parts(heard)
    if any(w in action_words for w in words):
        return True
    cwords = {w for c in s.controls if c.enabled for w in norm_parts(c.name) if len(w) >= 3}
    return any(similarity(w, c) >= threshold - 1e-9 for w in words if len(w) >= 3 for c in cwords)


# ---- Settings from understand.yaml ----------------------------------------------------------

@dataclass
class SlmSettings:
    menu_exclude: set[str]
    max_controls: int
    action_words: set[str]
    control_word_similarity: float
    known_apps: list[str]


def load_settings(path: Path) -> SlmSettings:
    d = yaml.safe_load(path.read_text(encoding="utf-8"))
    slm = d["slm"]
    return SlmSettings(
        menu_exclude=set(slm.get("menu_exclude") or []),
        max_controls=int(slm.get("max_controls", 50)),
        action_words=set(slm.get("action_words") or []),
        control_word_similarity=float(slm.get("control_word_similarity", 0.6)),
        known_apps=list(d.get("known_apps") or []),
    )


# ---- Self-test against the C# tests and README ----------------------------------------------

def fake_outlook(field_focused: bool, list_state: str = "none") -> Screen:
    """FakeScreenModel.Outlook (src/Assistant.Harness/FakeScreenModel.cs)."""
    return Screen(
        process="OUTLOOK.EXE", app="Outlook", title="Re: Quarterly review - Message",
        field_name="Message body" if field_focused else None,
        field_type="Document" if field_focused else None,
        field_kind="rich_text" if field_focused else None,
        field_is_password=False, list_state=list_state,
        controls=[
            Control("c1", "Send", "Button", [12, 140, 64, 56], ["invoke"]),
            Control("c2", "Attach File", "Button", [90, 140, 72, 56], ["invoke", "expand_collapse"]),
            Control("c3", "Sent Items", "TreeItem", [8, 420, 180, 28], ["selection_item"]),
            Control("c4", "Message body", "Document", [200, 300, 900, 500], ["value"]),
        ])


def selftest(prompt: Prompt) -> list[str]:
    errors = []

    def check(cond, msg):
        if not cond:
            errors.append(msg)

    menu = prompt.menu(fake_outlook(False))
    labels = {it.label: it.number for it in menu}
    # README (Block 6b): "2. switch to <app>", "7. scroll down", "11. click Send", "17. go to Sent Items"
    for label, n in [("switch to <app>", 2), ("scroll down", 7), ("click Send", 11), ("go to Sent Items", 17)]:
        check(labels.get(label) == n, f"README pins {n}. {label}; port gives {labels.get(label)}")
    # SlmEscalationTests.Menu_has_one_item_per_usable_control_and_the_commands_without_one
    for label in ["click Send", "click Attach File", "expand Attach File", "go to Sent Items", "scroll down",
                  "switch to <app>", "close window"]:
        check(label in labels, f"menu lacks {label}")
    check("click Sent Items" not in labels, "a tree item must not get click")
    check(len(labels) == len(menu), "duplicate labels")
    # Menu_leaves_out_excluded_commands_and_ones_not_valid_now
    for label in ["pause listening", "command mode", "next item", "new line"]:
        check(label not in labels, f"menu should not have {label}")
    check(not any("wake up" in l for l in labels), "wake up is sleep-only")
    in_list = {it.label for it in prompt.menu(fake_outlook(True, "bullet"))}
    check("next item" in in_list and "new line" in in_list, "list commands missing in a bullet list")
    # README: commands alone = 10 items with no field focused
    check(sum(1 for it in menu if it.control is None) == 10, "commands-only menu should have 10 items")
    # Menu_never_offers_a_password_field_and_at_most_max_controls
    s = fake_outlook(True)
    s.controls = [Control(f"x{i}", f"Button {i}", "Button", [i * 10, 0, 10, 10], ["invoke"]) for i in range(1, 61)] \
        + [Control("pw", "Password", "Edit", [0, 0, 10, 10], ["invoke"])]
    check(len(prompt.usable_controls(s)) == 50, "max_controls")
    m = prompt.menu(s)
    check(not any(it.control and it.control.id == "pw" for it in m), "password control on the menu")
    u = prompt.user("please send", m, s, [])
    check("1. open <app>" in u and "click Button 1" in u and u.index("MENU:") < u.index("RECENT COMMANDS"), "user prompt layout")
    # Heard text
    check(heard_text("Move up a little.") == "move up a little", "heard normalisation")
    check(heard_text("the the window") == "the window", "repeat merge")
    check(heard_text("Don't c c close it") == "dont close it", "fragment merge")
    return errors
