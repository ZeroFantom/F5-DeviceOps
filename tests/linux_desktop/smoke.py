"""Exercise the actual unified Linux launcher. Invoke via run.py only."""
import configparser
import hashlib
import os
from pathlib import Path
import shlex
import subprocess
import sys
import threading
import time
import traceback

from gi.repository import Gio, GLib

from watcher import Watcher
from x11 import Display, windows


def digest(path):
    value = hashlib.sha256()
    with path.open("rb") as stream:
        while chunk := stream.read(1024 * 1024):
            value.update(chunk)
    return value.digest()


def menu_entry(source, entry, executable):
    subprocess.run(["desktop-file-validate", entry], check=True)
    parsed = configparser.ConfigParser(interpolation=None)
    parsed.read(entry, encoding="utf-8")
    main = parsed["Desktop Entry"]
    assert main["Type"] == "Application" and main["Terminal"] == "false"
    assert shlex.split(main["Exec"]) == [str(executable), "--desktop", "agent"]
    assert shlex.split(parsed["Desktop Action Choose"]["Exec"]) == [str(executable), "--desktop", "choose"]
    icon = executable.with_name("f5-deviceops.png")
    assert Path(main["Icon"]) == icon and icon.read_bytes().startswith(b"\x89PNG\r\n\x1a\n")
    assert entry.stat().st_mode & 0o777 == 0o600 and executable.stat().st_mode & 0o777 == 0o700
    assert digest(source) == digest(executable)
    application = Gio.DesktopAppInfo.new_from_filename(str(entry))
    assert application is not None
    print("PASS XDG launcher, choose action, permissions, icon and installed image digest")
    return application


def exercise(source, scenario, watcher, process):
    display = Display()
    data = Path(os.environ["XDG_DATA_HOME"])
    entry = data / "applications/f5-deviceops.desktop"
    installed = data / "F5-DeviceOps/app/F5-DeviceOps"
    agent = process(source)

    def wait(predicate, description, timeout=15, running=True):
        until = time.monotonic() + timeout
        while time.monotonic() < until:
            if running and agent.poll() is not None:
                raise RuntimeError(f"{description}: F5 exited {agent.returncode}")
            result = predicate()
            if result:
                return result
            time.sleep(0.12)
        raise TimeoutError(f"{description}, visible windows {windows()}")

    def shown():
        def station():
            visible = windows()
            if len(visible) == 1 and "агент" in visible[0][1].lower():
                return visible[0][0]

        return wait(station, "expected exactly one station window", 45)

    def hide():
        display.close_window(shown())
        wait(lambda: not windows(), "station did not hide")
        time.sleep(0.4)
        assert agent.poll() is None and not windows()

    def minimize_and_exit():
        window = shown()
        display.close_window(window)
        wait(lambda: display.minimize_requested(window), "expected taskbar minimize request")
        display.click_exit(window)
        assert agent.wait(15) == 0
        print("PASS no tray host, close requests minimize and the footer exits")

    def same_instance():
        shown()
        time.sleep(0.4)
        assert len(watcher.items) == 1 and watcher.item_owner() == agent.pid
        assert agent.poll() is None and len(windows()) == 1

    shown()
    wait(entry.is_file, "desktop entry not installed", 30)
    app = menu_entry(source, entry, installed)
    if scenario == "absent":
        minimize_and_exit()
        return

    wait(lambda: watcher.items, "tray registration missing")
    assert watcher.item_owner() == agent.pid
    wait(lambda: "F5" in watcher.read("Title"), "tray title missing")
    pixmaps = watcher.read("IconPixmap")
    assert any(w >= 16 and h >= 16 and len(pixels) == w*h*4 and any(pixels[::4])
               for w, h, pixels in pixmaps)
    actions = wait(watcher.actions, "tray menu missing")
    assert "Открыть F5" in actions and "Выход" in actions, actions
    assert "Открыть веб-панель" not in actions, "unexpected server action in Agent"
    print("PASS tray owner, title, icon and enabled actions", list(actions))

    # Allow the agent to observe its own registration before the first close.
    time.sleep(0.6)
    hide()
    if scenario == "loss":
        watcher.release()
        shown()
        print("PASS losing the tray restores the hidden station")
        minimize_and_exit()
        return

    watcher.activate()
    shown()
    hide()
    watcher.click(actions["Открыть F5"])
    shown()
    print("PASS WM_DELETE_WINDOW, tray activation and native menu restore")

    hide()
    for _ in range(2):  # First hidden, then already visible.
        second = process(installed)
        assert second.wait(30) == 0
        same_instance()
    hide()
    assert app.launch([], None)
    same_instance()
    print("PASS installed command and desktop entry reopen the same process")

    hide()
    try:
        watcher.click(actions["Выход"])
    except GLib.Error as error:
        # The process can drop the bus connection before sending the Event reply.
        if not error.matches(Gio.dbus_error_quark(), Gio.DBusError.NO_REPLY):
            raise
    assert agent.wait(20) == 0
    wait(lambda: not watcher.registered(), "tray name still owned", running=False)
    assert not windows() and len(watcher.items) == 1
    print("PASS menu exit releases tray and closes the agent")


def main():
    if not __debug__ or Path.cwd() != Path.home() or not Path.home().parent.name.startswith("f5-desktop-"):
        raise SystemExit("Use run.py to create a disposable desktop")
    binary, scenario = sys.argv[1:]
    watcher = None if scenario == "absent" else Watcher()
    loop = GLib.MainLoop()
    failed = True

    def worker():
        nonlocal failed
        children = []
        with open("agent.log", "w+b") as output:
            def start(executable):
                child = subprocess.Popen([executable, "--desktop", "agent"], stdin=subprocess.DEVNULL,
                                         stdout=output, stderr=output)
                children.append(child)
                return child

            try:
                exercise(Path(binary), scenario, watcher, start)
                failed = False
            except Exception:
                traceback.print_exc()
                output.seek(0)
                print(output.read().decode(errors="replace")[-1500:])
            finally:
                for child in children:
                    if child.poll() is None:
                        child.terminate()
                        try:
                            child.wait(5)
                        except subprocess.TimeoutExpired:
                            child.kill()
                            child.wait()
                GLib.idle_add(loop.quit)

    # Serve incoming watcher calls while the test waits on real D-Bus replies.
    thread = threading.Thread(target=worker, daemon=True)
    thread.start()
    loop.run()
    thread.join()
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
