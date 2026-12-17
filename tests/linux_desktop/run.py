"""Run each graphical Linux Agent smoke in a fresh X11, D-Bus and user session."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def run(binary, scenario):
    print(f"Testing --desktop agent ({scenario})", flush=True)
    with tempfile.TemporaryDirectory(prefix="f5-desktop-") as root:
        # A space in XDG_DATA_HOME exercises quoting in the installed desktop entry.
        env = {
            "PATH": os.environ["PATH"], "LC_ALL": "C.UTF-8", "NO_AT_BRIDGE": "1",
            "XDG_CURRENT_DESKTOP": "KDE", "XDG_SESSION_TYPE": "x11",
        }
        for key, name in {
            "HOME": "home", "XDG_DATA_HOME": "data F5", "XDG_CONFIG_HOME": "config",
            "XDG_STATE_HOME": "state", "XDG_RUNTIME_DIR": "runtime", "XDG_CACHE_HOME": "cache",
            "DOTNET_BUNDLE_EXTRACT_BASE_DIR": "bundle",
        }.items():
            folder = Path(root) / name
            folder.mkdir(mode=0o700)
            env[key] = str(folder)

        subprocess.run([
            "xvfb-run", "-a", "-s", "-screen 0 960x750x24 -nolisten tcp",
            "dbus-run-session", "--", sys.executable, "-B", "-u",
            Path(__file__).resolve().with_name("smoke.py"), binary, scenario,
        ], check=True, cwd=env["HOME"], env=env)


if __name__ == "__main__":
    scenarios = ("watcher", "absent", "loss")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("binary", type=Path, help="published F5 standalone Linux x64 executable")
    parser.add_argument("scenario", choices=scenarios, nargs="?", help="default: run all three")
    args = parser.parse_args()
    binary = args.binary.resolve(strict=True)
    if not binary.is_file() or not os.access(binary, os.X_OK):
        parser.error("Pass an executable file")
    for tool in ("xvfb-run", "Xvfb", "xauth", "dbus-run-session", "desktop-file-validate", "xwininfo"):
        if not shutil.which(tool):
            parser.error(f"Required utility not found: {tool}")
    for scenario in ([args.scenario] if args.scenario else scenarios):
        run(binary, scenario)
