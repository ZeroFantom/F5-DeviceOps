"""Install the unified release to a disposable XDG home without starting a GUI or a server."""
import configparser
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile


def verify(binary, home):
    data = home / "Данные F5"
    state = home / "state"
    env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(data), XDG_STATE_HOME=str(state))
    for key in ("F5_DATA_DIR", "DISPLAY", "WAYLAND_DISPLAY"):
        env.pop(key, None)

    def launch(*args, executable=binary, success=True):
        result = subprocess.run([executable, *args], env=env, cwd=home, capture_output=True, text=True, timeout=90)
        assert (result.returncode == 0) == success, (args, result.stderr)
        return result.stdout.strip()

    app = data / "F5-DeviceOps/app/F5-DeviceOps"
    entry = data / "applications/f5-deviceops.desktop"
    registry = state / "f5-deviceops/agent/station.json"
    db = data / "F5-DeviceOps/server/database"
    version = launch("--version")
    launch("--desktop", "both", success=False)
    launch("--install-desktop", "server", "--agent", success=False)
    assert not app.exists() and not entry.exists()
    for path in (db, registry):
        path.parent.mkdir(parents=True, mode=0o700)
        path.write_text("unchanged", encoding="utf-8")
    launch("--install-desktop", "server")
    assert app.is_file() and not app.is_symlink() and stat.S_IMODE(app.stat().st_mode) == 0o700
    assert launch("--version", executable=app) == version
    before = app.stat()
    for role in ("server", "agent", "both", "choose"):
        launch("--install-desktop", role, executable=app)
        assert before.st_ino == app.stat().st_ino
        if shutil.which("desktop-file-validate"):
            subprocess.run(["desktop-file-validate", entry], check=True)
        parser = configparser.ConfigParser(interpolation=None)
        parser.read(entry, encoding="utf-8")
        main = parser["Desktop Entry"]
        assert main["Terminal"] == "false" and main["Exec"] == f'"{app}" --desktop {role}'
        assert parser["Desktop Action Choose"]["Exec"] == f'"{app}" --desktop choose'
        assert Path(main["Icon"]).read_bytes().startswith(b"\x89PNG")
    launch("--remove-desktop", executable=app)
    assert not app.exists() and not entry.exists()
    entry.symlink_to(db)
    launch("--install-desktop", success=False)
    launch("--remove-desktop", success=False)
    assert entry.is_symlink()
    assert all(path.read_text(encoding="utf-8") == "unchanged" for path in (db, registry))
    print("PASS: Linux menu, role switch, installed copy, ownership and data preservation")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as work:
        verify(Path(sys.argv[1]).resolve(strict=True), Path(work))
