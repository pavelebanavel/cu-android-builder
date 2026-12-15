#!/usr/bin/env python3
"""Drive the running Android port from the PC (needs a build from scripts/build_debug.sh).

  cushell.py                          interactive shell
  cushell.py heal                     one game console command
  cushell.py :start sandbox           start the app if needed and go to the sandbox
  cushell.py :start world --layer 5   new run, then the game's own `skiplayer 5`
  printf 'heal\\ntp 0,0\\n' | cushell.py   several commands, stops at the first failure

Options (before the command): -s SERIAL (or ANDROID_SERIAL), --json.
Exit status: 0 ok, 1 the game rejected a command, 2 cannot talk to the game.
"Rejected" means the console reported an invalid or failed command; mod commands that
only print their own error text still exit 0, so read the output.

Plain lines are the game's console commands (`help` lists them). Shell commands:
  :start menu|sandbox|<course>|continue
  :start world [preset] [--layer N]   presets: normal relaxed paradise desolate unchipped endless
  :status      menu / loading / world, layer, course
  :log [N]     last N console lines (output of delayed commands, errors)
  :launch      start the app and wait until it answers
  :stop        force-stop the app
  :help, :quit
`:start world` begins a NEW run and may overwrite the save on the phone.
"""
import argparse
import json
import os
import re
import socket
import subprocess
import sys
import time

PKG = "com.pavelebanavel.casualtiesunknown.port"
ACTIVITY = PKG + "/com.pavlevan.ports.UnityPlayerActivity"
SOCKET = "localabstract:cu-debugshell"
TAGS = re.compile(r"</?(?:color|alpha|size|b|i)\b[^>]*>")


class Unreachable(Exception):
    pass


class Shell:
    def __init__(self, serial):
        self.adb_cmd = ["adb"] + (["-s", serial] if serial else [])

    def adb(self, *args):
        try:
            p = subprocess.run(self.adb_cmd + list(args), capture_output=True, text=True, timeout=30)
        except (OSError, subprocess.TimeoutExpired) as e:
            raise Unreachable(f"adb failed: {e}")
        if p.returncode:
            raise Unreachable("adb: " + (p.stderr or p.stdout).strip())
        return p.stdout.strip()

    def request(self, line):
        port = self.adb("forward", "tcp:0", SOCKET)
        try:
            with socket.create_connection(("127.0.0.1", int(port)), timeout=25) as conn:
                conn.sendall((line + "\n").encode())
                data = conn.makefile("rb").readline()
        except OSError as e:
            raise Unreachable(f"no answer from the game: {e}")
        finally:
            self.adb("forward", "--remove", "tcp:" + port)
        if not data:
            raise Unreachable("the debug shell is not there: game not running, "
                              "still booting, or built without it")
        reply = json.loads(data)
        if reply.get("busy"):
            raise Unreachable(reply["lines"][0])
        reply["lines"] = [TAGS.sub("", text) for text in reply.get("lines", [])]
        return reply

    def launch(self):
        self.adb("shell", "input", "keyevent", "KEYCODE_WAKEUP")
        self.adb("shell", "am", "start", "-n", ACTIVITY)
        return self.wait(lambda s: s["state"] != "loading", 120)

    def wait(self, done, seconds):
        end = time.monotonic() + seconds
        last = "no reply"
        while time.monotonic() < end:
            try:
                status = self.request(":status")
                if not status["ok"] or done(status):
                    return status
                last = "state " + status.get("state", "?")
            except Unreachable as e:
                last = str(e)
            time.sleep(1)
        raise Unreachable(f"gave up after {seconds}s ({last})")

    def start(self, words):
        layer = None
        if "--layer" in words:
            i = words.index("--layer")
            if i + 1 >= len(words) or not words[i + 1].isdigit() or words[:1] not in (["world"], ["continue"]):
                return {"ok": False, "lines": ["usage: :start world [preset] --layer N"]}
            layer = words[i + 1]
            words = words[:i] + words[i + 2:]
        try:
            self.request(":status")
        except Unreachable:
            self.launch()
        reply = self.request(" ".join([":start"] + words))
        if not reply["ok"]:
            return reply
        want = "menu" if words[0] == "menu" else "world"
        status = self.wait(lambda s: s["state"] == want, 400)
        if status["ok"] and layer is not None:
            reply = self.request("skiplayer " + layer)
            if not reply["ok"]:
                return reply
            status = self.wait(lambda s: s["state"] == "world", 400)
        return status

    def run(self, line):
        words = line.split()
        if words[0] == ":help":
            return {"ok": True, "lines": [__doc__]}
        if words[0] == ":launch":
            return self.launch()
        if words[0] == ":stop":
            self.adb("shell", "am", "force-stop", PKG)
            return {"ok": True, "lines": ["stopped"]}
        if words[0] == ":start" and len(words) > 1:
            return self.start(words[1:])
        return self.request(line)


def show(reply, as_json):
    if as_json:
        print(json.dumps(reply, ensure_ascii=False), flush=True)
        return
    for text in reply.get("lines", []):
        print(text)
    if "state" in reply:
        print(" ".join(f"{k}={reply[k]}" for k in ("state", "scene", "layer", "tutorial", "course") if k in reply))
    sys.stdout.flush()


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("-s", "--serial", default=os.environ.get("ANDROID_SERIAL"))
    ap.add_argument("--json", action="store_true")
    ap.add_argument("command", nargs=argparse.REMAINDER)
    args = ap.parse_args()
    shell = Shell(args.serial)

    def execute(line):
        try:
            reply = shell.run(line)
        except Unreachable as e:
            show({"ok": False, "lines": [str(e)]}, args.json)
            return 2
        show(reply, args.json)
        return 0 if reply["ok"] else 1

    if args.command:
        return execute(" ".join(args.command))
    interactive = sys.stdin.isatty()
    if interactive:
        try:
            import readline  # noqa: F401  line editing and history
        except ImportError:
            pass
        print("game console over adb; :help for shell commands, :quit to leave")
    status = 0
    while True:
        try:
            line = input("cu> " if interactive else "").strip()
        except (EOFError, KeyboardInterrupt):
            break
        if not line or line.startswith("#"):
            continue
        if line in (":quit", ":q"):
            break
        status = execute(line)
        if status and not interactive:
            return status
    return 0 if interactive else status


if __name__ == "__main__":
    sys.exit(main())
