"""Records what the voice console does, and compares two recordings.

Made for stage 2 of the new UI (docs/ui-stage-2-brief.md): the engine moves out of the console, and nothing may change for
whoever uses the console. Record the old build, record the new build, compare.

  python tools/console-check/console_check.py record  <build folder> <out folder> [<part> ...]
  python tools/console-check/console_check.py compare <folder A> <folder B> [<more folders like A> ...]

<build folder> holds Assistant.Voice.exe. The console always runs with --no-act, so it never clicks or types.
The recordings hold spoken words: keep them under logs/, which git ignores.

  flags     the help text, --apps, --slm (starts and stops the model server)
  start     a normal start, every typed command, quit; start time and memory; its own log folder
  default   a normal start with the default log folder, then quit
  barclose  a start, then the bar's close button: the console must end by itself
  restart   five times "restart", and after each: does it listen, how many bars, threads, model servers, who has port 8000, memory
  talk-key  holds the talk key for two seconds, before and after a restart, and reads what the bar says; double taps it, too
  replay    --replay-text on demo/output/feedback, --replay-audio on recordings/script-v2
  wav       24 clips from recordings/, three at a time, with an empty Notepad in front. Waits until nobody has used the
            PC for a while before it brings Notepad forward, and runs a clip again if another window came in front.

  replay-dictating, wav-dictating
            the same with mode_follows_focus on, in a copy of the build folder: with the setting as it is (off), the console
            starts in command mode, so nothing in wav is typed (nor in replay, in builds from before 23 Dec 2026)

compare ignores times, process numbers, memory sizes and how many buttons Notepad shows. With more folders like A, a line that differs from A but is in one
of them counts as "differs by itself".
"""
import ctypes as C
import ctypes.wintypes as W
import difflib
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CLIPS = [f"stt-test/session1/{n:02}.wav" for n in (1, 4, 7, 10, 11, 13, 15, 22, 24, 26, 29, 42, 45, 50, 54, 62, 68, 74)] + \
        [f"script-v2/{p}.wav" for p in ("heera/A1", "heera/A7", "heera/A19", "ravi/A5", "ravi/A11", "ravi/A22")]
DICTATED = [c for c in CLIPS if c.startswith("script-v2")] + [f"stt-test/session1/{n:02}.wav" for n in (11, 24, 42, 50, 62, 68)]
TYPED = ["help", "apps word", "slm", "cache", "history", "vocabulary", "chat", "json on", "json off", "hands-free on", "hands-free off",
         "act off", "screen", "quit"]
READY = ("Hold ", "Listening hands-free")

u32 = C.WinDLL("user32", use_last_error=True)
k32 = C.WinDLL("kernel32", use_last_error=True)
psapi = C.WinDLL("psapi", use_last_error=True)
u32.GetForegroundWindow.restype = W.HWND
for f in (u32.SetForegroundWindow, u32.IsWindowVisible, u32.IsWindow):
    f.argtypes = [W.HWND]
u32.GetWindowTextW.argtypes = u32.GetClassNameW.argtypes = [W.HWND, W.LPWSTR, C.c_int]
u32.GetWindowThreadProcessId.argtypes = [W.HWND, C.POINTER(W.DWORD)]
u32.ShowWindow.argtypes = [W.HWND, C.c_int]
u32.GetWindowRect.argtypes = [W.HWND, C.POINTER(W.RECT)]


class LastInput(C.Structure):
    _fields_ = [("size", W.UINT), ("time", W.DWORD)]


class Memory(C.Structure):
    _fields_ = [("size", W.DWORD), ("faults", W.DWORD)] + [(n, C.c_size_t) for n in ("peak_ws", "ws", "a", "b", "c", "d", "pagefile", "peak_pagefile", "private")]


def idle_s():
    last = LastInput(C.sizeof(LastInput), 0)
    u32.GetLastInputInfo(C.byref(last))
    return ((k32.GetTickCount() - last.time) & 0xFFFFFFFF) / 1000


def threads(process):
    """How many threads of each name the process has (.NET gives its named threads to Windows)."""
    k32.OpenThread.restype = W.HANDLE
    k32.GetThreadDescription.argtypes = [W.HANDLE, C.POINTER(C.c_void_p)]
    k32.LocalFree.argtypes = [C.c_void_p]

    class Entry(C.Structure):
        _fields_ = [("size", W.DWORD), ("usage", W.DWORD), ("id", W.DWORD), ("owner", W.DWORD), ("a", W.LONG), ("b", W.LONG), ("c", W.DWORD)]

    k32.CreateToolhelp32Snapshot.restype = W.HANDLE
    shot = W.HANDLE(k32.CreateToolhelp32Snapshot(4, 0))
    entry, names, total = Entry(C.sizeof(Entry)), {}, 0
    more = k32.Thread32First(shot, C.byref(entry))
    while more:
        if entry.owner == process.pid:
            total += 1
            handle, text = W.HANDLE(k32.OpenThread(0x0800, False, entry.id)), C.c_void_p()
            if handle.value:
                k32.GetThreadDescription(handle, C.byref(text))
                name = C.wstring_at(text.value) if text.value else ""
                k32.LocalFree(text)
                k32.CloseHandle(handle)
                if name and not name.startswith((".NET", "Finalizer")):
                    names[name] = names.get(name, 0) + 1
        more = k32.Thread32Next(shot, C.byref(entry))
    k32.CloseHandle(shot)
    return total, dict(sorted(names.items()))


def handles(process):
    count = W.DWORD()
    k32.GetProcessHandleCount(W.HANDLE(int(process._handle)), C.byref(count))
    return count.value


def nobody_there(idle):
    """Waits until no key and no mouse has been used for a while."""
    told = False
    while idle_s() < idle:
        if not told:
            print(f"  (the PC is in use: waiting for {idle} s without a key or the mouse)", flush=True)
            told = True
        time.sleep(1)


def memory_mb(process):
    m = Memory(C.sizeof(Memory))
    psapi.GetProcessMemoryInfo(W.HANDLE(int(process._handle)), C.byref(m), m.size)
    return round(m.ws / 2**20), round(m.private / 2**20)


def windows():
    """Every top-level window that is shown: (handle, class, title, process id), front to back."""
    found = []

    def one(h, _):
        if u32.IsWindowVisible(h):
            title, cls, pid = C.create_unicode_buffer(300), C.create_unicode_buffer(300), W.DWORD()
            u32.GetWindowTextW(h, title, 300)
            u32.GetClassNameW(h, cls, 300)
            u32.GetWindowThreadProcessId(h, C.byref(pid))
            found.append((h, cls.value, title.value, pid.value))
        return True

    u32.EnumWindows(C.WINFUNCTYPE(W.BOOL, W.HWND, W.LPARAM)(one), 0)
    return found


class Run:
    """One console: its lines with the second each came, what is typed into it, and how it ended."""

    def __init__(self, exe, args):
        self.args, self.lines, self.t0 = args, [], time.perf_counter()
        env = dict(os.environ)
        env.setdefault("DOTNET_ROOT", os.path.join(os.environ["USERPROFILE"], ".dotnet"))
        self.p = subprocess.Popen([str(exe), *args], cwd=ROOT, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                  creationflags=0x08000000)
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        for raw in self.p.stdout:
            self.lines.append((time.perf_counter() - self.t0, raw.decode("utf-8", "replace").rstrip("\r\n")))

    def wait_for(self, starts, seconds, after=0):
        """The time of the first line from <after> on that has one of these texts; None when none comes in time."""
        until = time.perf_counter() + seconds
        while time.perf_counter() < until:
            for t, line in self.lines[after:]:
                if any(s in line for s in starts):
                    return t
            if self.p.poll() is not None and not self.reader.is_alive():
                return None
            time.sleep(0.05)
        return None

    def quiet(self, seconds, at_most):
        """Waits until no line has come for a while."""
        until = time.perf_counter() + at_most
        while time.perf_counter() < until:
            if (time.perf_counter() - self.t0) - (self.lines[-1][0] if self.lines else 0) > seconds:
                return
            time.sleep(0.05)

    def type(self, line):
        self.lines.append((time.perf_counter() - self.t0, f">>> {line}"))
        self.p.stdin.write((line + "\n").encode())
        self.p.stdin.flush()

    def end(self, seconds):
        try:
            code = self.p.wait(seconds)
        except subprocess.TimeoutExpired:
            self.p.kill()  # only ever the console this script started
            code = "did not end"
        self.reader.join(5)
        return code

    def save(self, path, code, **numbers):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("\n".join([f"$ {' '.join(self.args)}", *(line for _, line in self.lines), f"exit code {code}"]) + "\n", encoding="utf-8")
        (path.parent / (path.stem + ".times.json")).write_text(json.dumps({"seconds": [round(t, 2) for t, _ in self.lines], **numbers}), encoding="utf-8")


def dictating(exe):
    """The same console in a copy of its folder (hard links), where only mode_follows_focus differs."""
    copy = exe.parent.parent / (exe.parent.name + "-dictating") if exe.parent.parent.name == "engine-stage-2" else ROOT / "logs/engine-stage-2/new-build-dictating"
    if copy.exists():
        shutil.rmtree(copy)
    shutil.copytree(exe.parent, copy, copy_function=os.link)
    settings = copy / "data/understand.yaml"
    text = settings.read_text(encoding="utf-8")
    changed = re.sub(r"(?m)^(\s*mode_follows_focus:\s*)false", r"\1true", text)
    assert changed != text, "mode_follows_focus: false is not in understand.yaml"
    settings.unlink()  # a hard link: writing into it would change the build folder's own file
    settings.write_text(changed, encoding="utf-8")
    return copy / exe.name


NOT_AT_ONCE = threading.Lock()


def take_turns():
    """Consoles that start in the same instant can fail: all of them write %TEMP%\\voicepc\\ort-no-spin.cfg (VoicePc.Recognition)."""
    with NOT_AT_ONCE:
        time.sleep(1)


class Alone:
    """One at a time over all copies of this script: a timed start and the clips would slow each other down."""

    def __enter__(self):
        k32.CreateMutexW.restype = W.HANDLE
        k32.WaitForSingleObject.argtypes = k32.ReleaseMutex.argtypes = k32.CloseHandle.argtypes = None
        self.handle = W.HANDLE(k32.CreateMutexW(None, False, "console-check"))
        k32.WaitForSingleObject(self.handle, 0xFFFFFFFF)

    def __exit__(self, *_):
        k32.ReleaseMutex(self.handle)
        k32.CloseHandle(self.handle)


def simple(exe, out, name, args, seconds=120, models=False):
    for _ in range(3):
        if models:
            take_turns()
        run = Run(exe, args)
        run.p.stdin.close()
        code = run.end(seconds)
        if not any("ort-no-spin.cfg" in line for _, line in run.lines):
            break
    run.save(out / f"{name}.txt", code, took_s=round(time.perf_counter() - run.t0, 2))
    print(f"  {name}: exit code {code}, {len(run.lines)} lines, {time.perf_counter() - run.t0:.1f} s", flush=True)
    return code


def flags(exe, out):
    several([lambda: simple(exe, out, "help", ["--what-can-it-do"]), lambda: simple(exe, out, "apps", ["--apps"]), lambda: simple(exe, out, "apps-word", ["--apps", "word"])], 3)
    with Alone():
        simple(exe, out, "slm", ["--slm"], 240)


def several(jobs, at_once):
    gate = threading.Semaphore(at_once)

    def one(job):
        with gate:
            job()

    threads = [threading.Thread(target=one, args=(j,)) for j in jobs]
    for t in threads:
        t.start()
    for t in threads:
        t.join()


def start(exe, out, name="start", log=True, typed=TYPED, wait_model=True, extra=()):
    with Alone():
        start_alone(exe, out, name, log, typed, wait_model, extra)


def start_alone(exe, out, name, log, typed, wait_model, extra):
    args = ["--no-act", *extra] + (["--log", str(out / name / "voice-log.jsonl")] if log else [])
    run = Run(exe, args)
    ready = run.wait_for(READY, 90)
    time.sleep(1)
    ws, private = memory_mb(run.p)
    model = run.wait_for(["the model answers now", "Block 6b model: OpenVINO"], 120) if wait_model else None
    run.quiet(1.5, 10)
    for line in typed:
        run.type(line)
        if line != "quit":
            run.quiet(3 if line in ("slm", "cache", "screen") else 1, 20)
    quit_at = time.perf_counter()
    code = run.end(60)
    stop_s = round(time.perf_counter() - quit_at, 2)
    run.save(out / f"{name}.txt", code, ready_s=ready, model_s=model, working_set_mb=ws, private_mb=private, stop_s=stop_s)
    print(f"  {name}: ready after {ready} s, model after {model} s, {ws} MB working set, {private} MB private, ended in {stop_s} s with {code}", flush=True)


PRESS_CLOSE = """
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$window = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]%d)
$named = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Close voice control')
$button = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $named)
if ($button) { $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); 'pressed' }
"""


def barclose(exe, out):
    with Alone():
        barclose_alone(exe, out)


def barclose_alone(exe, out):
    run = Run(exe, ["--no-act", "--no-slm-start", "--log", str(out / "barclose" / "voice-log.jsonl")])
    run.wait_for(READY, 90)
    run.quiet(1.5, 10)
    bar = next(w[0] for w in windows() if w[3] == run.p.pid and w[2] == "Voice control")
    nobody_there(20)
    # The bar shows its close button only while the mouse is over it.
    mouse, box = W.POINT(), W.RECT()
    u32.GetCursorPos(C.byref(mouse))
    u32.GetWindowRect(bar, C.byref(box))
    u32.SetCursorPos((box.left + box.right) // 2, box.top + 30)
    time.sleep(0.6)
    pressed = subprocess.run(["powershell", "-NoProfile", "-Command", PRESS_CLOSE % bar], capture_output=True, text=True).stdout.strip()
    closed = time.perf_counter()
    u32.SetCursorPos(mouse.x, mouse.y)
    code = run.end(30)
    run.save(out / "barclose.txt", code, stop_s=round(time.perf_counter() - closed, 2))
    print(f"  barclose: X {pressed or 'not found'}, exit code {code}", flush=True)


def restart(exe, out, times=5, extra=()):
    with Alone():
        run = Run(exe, ["--no-act", *extra, "--log", str(out / "restart" / "voice-log.jsonl")])
        seen, rows, model = 0, [], "--no-slm-start" not in extra
        for n in range(times + 1):
            if n:
                seen = len(run.lines)
                asked = time.perf_counter() - run.t0
                run.type("restart")
            ready = run.wait_for(READY, 90, seen)
            answers = run.wait_for(["the model answers now", "Block 6b model: OpenVINO Model Server, model OpenVINO"], 120, seen) if model else None
            listens = run.wait_for(["(Microphone: Capturing"], 20, seen)
            run.quiet(2, 10)
            at = len(run.lines)
            for line in ("hands-free on", "hands-free off"):
                run.type(line)
                run.quiet(0.7, 5)
            hands_free = sum(line.startswith("  (hands-free o") for _, line in run.lines[at:]) == 2
            total, named = threads(run.p)
            servers = subprocess.run(["tasklist", "/fi", "imagename eq ovms.exe", "/nh"], capture_output=True, text=True).stdout.count("ovms.exe")
            port = subprocess.run(["netstat", "-ano", "-p", "tcp"], capture_output=True, text=True).stdout
            port = sum(":8000 " in line and "LISTENING" in line for line in port.splitlines())
            bars = sum(w[3] == run.p.pid and w[2] == "Voice control" for w in windows())
            ws, private = memory_mb(run.p)
            rows.append(dict(start=n, ready_s=round(ready - (asked if n else 0), 1) if ready else None, listens=listens is not None, hands_free=hands_free, model=answers is not None,
                             bars=bars, model_servers=servers, port_8000=port, working_set_mb=ws, private_mb=private, threads=total, handles=handles(run.p), named=named))
            print("  " + ", ".join(f"{k} {v}" for k, v in rows[-1].items() if k != "named"), flush=True)
            if n in (0, times):
                print(f"    {named}", flush=True)
        run.type("quit")
        code = run.end(60)
        left = subprocess.run(["tasklist", "/fi", "imagename eq ovms.exe", "/nh"], capture_output=True, text=True).stdout.count("ovms.exe")
        run.save(out / "restart.txt", code, rows=rows)
        print(f"  restart: exit code {code}, {left} model server(s) left", flush=True)


BUTTONS = """
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$window = [Windows.Automation.AutomationElement]::FromHandle([IntPtr]%d)
$button = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
$window.FindFirst([Windows.Automation.TreeScope]::Descendants, $button).Current.Name
"""


def talk_key(exe, out):
    """Right Shift, sent as a keyboard would; the console takes it, so no other program gets it."""
    def key(down):
        u32.keybd_event(0xA1, 0x36, 1 if down else 3, 0)

    def bar_says():
        bar = next(w[0] for w in windows() if w[3] == run.p.pid and w[2] == "Voice control")
        return subprocess.run(["powershell", "-NoProfile", "-Command", BUTTONS % bar], capture_output=True, text=True).stdout.strip()

    with Alone():
        run, said = Run(exe, ["--no-act", "--no-slm-start", "--log", "none"]), []
        for n in range(2):
            seen = len(run.lines)
            if n:
                run.type("restart")
            run.wait_for(READY, 90, seen)
            run.wait_for(["(Microphone: Capturing"], 20, seen)
            run.quiet(1.5, 10)
            nobody_there(10)
            before = bar_says()
            key(True)
            try:
                time.sleep(0.6)
                held = bar_says()
            finally:
                key(False)
            time.sleep(0.8)
            after = bar_says()
            for down in (True, False, True, False):
                key(down)
                time.sleep(0.08)
            time.sleep(0.8)
            tapped = bar_says()
            run.type("hands-free off")
            run.quiet(0.7, 5)
            said.append((before, held, after, tapped))
            print("  " + ("after a restart: " if n else "at the start: ") + " | ".join(f"{k}: {v[:60]}" for k, v in zip(("before", "held", "released", "tapped twice"), said[-1])), flush=True)
        run.type("quit")
        run.save(out / "talk-key.txt", run.end(60))
        # "Hearing you" only means that somebody was talking just then.
        heard = [[v.replace("Hearing you", "Listening") for v in row] for row in said]
        print(f"  talk-key: {'the same' if heard[0] == heard[1] else 'DIFFERENT'} after a restart", flush=True)


def replay(exe, out, name=""):
    out = out / f"replay{name}"
    jobs = []
    for f in sorted((ROOT / "demo/output/feedback").glob("*.jsonl")):
        jobs.append(lambda f=f: simple(exe, out, f"replay-text-{f.stem}", ["--replay-text", str(f), str(out / "typed" / f.name)]))
    for voice in ("heera", "ravi"):
        for extra in ([], ["--extra-hotwords"]):
            audio = f"replay-audio-{voice}{'-extra' if extra else ''}"
            jobs.append(lambda voice=voice, extra=extra, audio=audio: simple(
                exe, out, audio, ["--replay-audio", str(ROOT / "recordings/script-v2" / voice), str(out / "typed" / f"{audio}.jsonl"), *extra], 300, models=True))
    several(jobs, 4)


class Notepad:
    """An empty file in Notepad, kept in front while clips are replayed."""

    def __init__(self):
        self.file = ROOT / "logs" / "engine-stage-2" / "empty.txt"
        self.file.parent.mkdir(parents=True, exist_ok=True)
        self.file.write_text("", encoding="utf-8")
        self.before, self.window = None, None

    def find(self):
        return next((h for h, cls, title, _ in windows() if cls == "Notepad" and title.lstrip("*").startswith(self.file.stem)), None)

    def bring(self, idle):
        """Waits until the PC is not in use, then puts Notepad in front. True when it is."""
        if self.window and u32.GetForegroundWindow() == self.window:
            return True
        nobody_there(idle)
        self.before = self.before or u32.GetForegroundWindow()
        self.window = self.window if self.window and u32.IsWindow(self.window) else self.find()
        if not self.window:
            subprocess.Popen(["notepad.exe", str(self.file)])
            for _ in range(100):
                time.sleep(0.1)
                self.window = self.find()
                if self.window:
                    break
            time.sleep(1.5)
        for _ in range(3):
            if u32.GetForegroundWindow() == self.window:
                return True
            u32.keybd_event(0x12, 0, 0, 0)  # Windows lets a program change the window in front right after a key: Alt, as Alt+Tab does
            u32.keybd_event(0x12, 0, 2, 0)
            u32.ShowWindow(self.window, 9)
            u32.SetForegroundWindow(self.window)
            time.sleep(0.5)
        if u32.GetForegroundWindow() != self.window:
            u32.ShowWindow(self.window, 6)  # minimised and opened again, Windows puts it in front
            time.sleep(0.3)
            u32.ShowWindow(self.window, 9)
            time.sleep(0.5)
        return u32.GetForegroundWindow() == self.window

    def give_back(self):
        if self.before and self.window and u32.GetForegroundWindow() == self.window and u32.IsWindow(self.before):
            u32.SetForegroundWindow(self.before)


def wav(exe, out, name="", clips=CLIPS, idle=20, at_once=3):
    out = out / f"wav{name}"
    same, pad, todo, tries = True, Notepad(), [c for c in clips if not (out / (c.replace("/", "-") + ".txt")).exists()], 0
    try:
        while todo and tries < 60:
            tries += 1
            if not pad.bring(idle):
                print("  Notepad did not come to the front; trying again", flush=True)
                time.sleep(5)
                continue
            with Alone():
                if not pad.bring(idle):
                    continue
                batch, runs = todo[:at_once], []
                for clip in batch:
                    take_turns()
                    name = clip.replace("/", "-")
                    (out / f"{name}.log.jsonl").unlink(missing_ok=True)  # the console adds to it
                    runs.append((clip, name, Run(exe, ["--no-act", "--json", "--no-slm-start", "--wav", f"recordings/{clip}", "--log", str(out / f"{name}.log.jsonl")])))
                same = True
                while any(r.p.poll() is None for *_, r in runs):
                    same = same and u32.GetForegroundWindow() == pad.window
                    time.sleep(0.05)
                for clip, name, run in runs:
                    code = run.end(60)
                    # On a busy PC Windows' list of apps can come too late (5 s): other names to listen for, so another run.
                    # And two consoles can still have started in the same instant (take_turns).
                    if same and not any(" 0 more from the Apps folder" in line or "ort-no-spin.cfg" in line for _, line in run.lines):
                        run.save(out / f"{name}.txt", code)
                        todo.remove(clip)
                    else:
                        (out / f"{name}.log.jsonl").unlink(missing_ok=True)
            print(f"  wav: {len(clips) - len(todo)} of {len(clips)}" + ("" if same else " (another window came in front: these run again)"), flush=True)
    finally:
        pad.give_back()


# ---- compare -------------------------------------------------------------------------------------------------------

MASKS = [
    (re.compile(r"\(process \d+\)"), "(process N)"),
    (re.compile(r"Never acted on: .* \(the window this console runs in"), "Never acted on: (the program this script runs in) (the window this console runs in"),
    (re.compile(r'("(?:\w+_ms|time|session|ms)": ?)(?:-?[\d.]+|"[^"]*"|null)'), r"\1N"),
    (re.compile(r'("timings_ms": ?)\{[^}]*\}'), r"\1N"),
    (re.compile(r"\b\d+(?:\.\d+)? ms\b"), "N ms"),
    (re.compile(r"ready before the transcript|the transcript waited N ms for it"), "ready before the transcript or not"),
    # Notepad shows more or fewer buttons with its width, and text reading (OCR) finds more or less on them.
    (re.compile(r"\b\d+ controls\b"), "N controls"),
    (re.compile(r'("(?:controls|hotwords)": ?)\d+'), r"\1N"),
    (re.compile(r'("control_id": ?)"[a-z]\d+"'), r"\1N"),
    (re.compile(r"\(OCR, (\w+?)(?:_cached)?: .*\)"), r"(OCR, \1)"),
    (re.compile(r'"ocr": ?\{.*?\}, ?|, ?"ocr": ?\{[^{}]*\}'), ""),
    (re.compile(r"\bRunning after \d+ s"), "Running after N s"),
    (re.compile(r"\bRAM \d+ MB|\bcache: \d+ MB"), "N MB"),
    (re.compile(r"\d{8}-\d{6}-[0-9a-f]{4}"), "SESSION"),
]


# In a live start these depend on the room and on the window in front, not on the build: what was heard, the microphone's own
# reports, OCR and the list of controls. The clips compare what is heard and understood.
LIVE = re.compile(r"^  \((Microphone|listening mode|OCR|Block 4: heard|Ignored|6b|Audio lost)|^  \S+ +[A-Z]\w+ +.*\[[\w, ]*\]$|^  \.\.\. ")
SCREEN = re.compile(r"^  screen: .*")


def lines_of(path, folder):
    text = path.read_text(encoding="utf-8", errors="replace").replace("\\\\", "\\").replace(str(folder), "<out>")
    for pattern, to in MASKS:
        text = pattern.sub(to, text)
    lines = text.splitlines()
    if path.name in ("start.txt", "default.txt", "barclose.txt"):
        lines = [SCREEN.sub("  screen: (what was in front)", line) for line in lines if not LIVE.search(line)]
    return lines


def compare(a, b, more):
    names = lambda d: {p.relative_to(d).as_posix() for p in d.rglob("*") if p.is_file() and not p.name.endswith(".times.json") and p.suffix != ".csv"}
    bad = 0
    in_a, in_b = names(a), names(b)
    for n in sorted(in_a - in_b):
        print(f"ONLY IN {a.name}: {n}")
        bad += 1
    for n in sorted(in_b - in_a):
        print(f"ONLY IN {b.name}: {n}")
        bad += 1
    same = order = itself = 0
    for n in sorted(in_a & in_b):
        x, y = lines_of(a / n, a), lines_of(b / n, b)
        if x == y:
            same += 1
        elif sorted(x) == sorted(y):
            order += 1
            print(f"same lines, other order: {n}")
        else:
            known = set(x)
            for m in more:
                if (m / n).exists():
                    known |= set(lines_of(m / n, m))
            diff = [d for d in difflib.unified_diff(x, y, lineterm="", n=0) if not d.startswith(("---", "+++", "@@"))]
            if more and all(d[1:] in known for d in diff if d.startswith("+")):
                itself += 1
                print(f"differs only as today's own runs do: {n}")
                continue
            bad += 1
            print(f"DIFFERS: {n}")
            # Long lines: from a little before the first place where they differ.
            old, new = [d[1:] for d in diff if d[0] == "-"], [d[1:] for d in diff if d[0] == "+"]
            at = len(os.path.commonprefix([old[0], new[0]])) - 60 if len(old) == len(new) == 1 else 0
            for d in diff[:12]:
                print("    " + d[0] + d[1:][max(0, at):][:230].encode("ascii", "replace").decode())
    print(f"{len(in_a & in_b)} files: {same} the same, {order} in another order, {itself} differ by themselves, {bad} different")
    for d in (a, b, *more):
        for t in sorted(d.glob("*.times.json")):
            v = json.loads(t.read_text(encoding="utf-8"))
            if "ready_s" in v:
                print(f"  {d.name} {t.name.split('.')[0]}: ready {v['ready_s']:.1f} s, model {v['model_s'] or 0:.1f} s, working set {v['working_set_mb']} MB, private {v['private_mb']} MB, stop {v['stop_s']} s")
    return bad


def main():
    if len(sys.argv) < 4 or sys.argv[1] not in ("record", "compare"):
        sys.exit(__doc__)
    a, b, rest = Path(sys.argv[2]).resolve(), Path(sys.argv[3]).resolve(), sys.argv[4:]
    if sys.argv[1] == "compare":
        sys.exit(1 if compare(a, b, [Path(r).resolve() for r in rest]) else 0)
    exe = a / "Assistant.Voice.exe"
    b.mkdir(parents=True, exist_ok=True)
    parts = {"flags": flags, "start": start, "default": lambda e, o: start(e, o, "default", log=False, typed=["quit"], wait_model=False),
             "barclose": barclose, "restart": restart, "talk-key": talk_key, "restart-no-model": lambda e, o: restart(e, o / "no-model", 5, ["--no-slm-start"]), "replay": replay, "wav": wav,
             "replay-dictating": lambda e, o: replay(dictating(e), o, "-dictating"), "wav-dictating": lambda e, o: wav(dictating(e), o, "-dictating", DICTATED)}
    for part in rest or parts:
        print(part, flush=True)
        parts[part](exe, b)


if __name__ == "__main__":
    main()
