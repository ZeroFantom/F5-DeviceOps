"""Live Linux release smoke. Requires a disposable x64 host with a private LAN address and free F5 ports."""
import json
import os
from pathlib import Path
import pty
import re
import secrets
import select
import signal
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request


BASE = "http://127.0.0.1:5275"
CLIENT = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def request(path, token, body=None, binary=False):
    data = None if body is None else json.dumps(body).encode()
    req = urllib.request.Request(BASE + "/api/v1/" + path, data, {
        "Origin": BASE, "Content-Type": "application/json", "Authorization": "Bearer " + token,
    })
    with CLIENT.open(req, timeout=60) as response:
        payload = response.read()
        return payload if binary else json.loads(payload) if payload else None


def setup(fd, child):
    # The first-run code must be obtained from the local console of our own isolated process.
    end = time.monotonic() + 120
    output = b""
    while time.monotonic() < end and child.poll() is None:
        if select.select([fd], [], [], 0.3)[0]:
            output = (output + os.read(fd, 65536))[-8192:]
            match = re.search(rb"\(10 [^\r\n]+?\): ([A-F0-9]{32})", output)
            if match:
                break
    else:
        raise RuntimeError("Server did not offer local setup")
    token = request("setup/session", "", {"code": match.group(1).decode()})["token"]

    def post(action, **fields):
        return request("setup/" + action, token, dict(fields, confirm=True))

    post("club", name="F5 Linux QA")
    post("https")
    post("ssh")
    password = secrets.token_urlsafe(5)[:6]
    for invalid in [password[:5], 'x' * 129]:
        try:
            post("owner", login="qauser", name="QA User", password=invalid, repeatPassword=invalid, existing=False)
        except urllib.error.HTTPError as error:
            assert error.code == 400
        else:
            raise AssertionError("Invalid owner password accepted")
    post("owner", login="qauser", name="QA User", password=password, repeatPassword=password, existing=False)
    pin = str(secrets.randbelow(90000000) + 10000000)
    post("pin", pin=pin, repeatPin=pin)
    post("nas/verify")
    assert post("check")["ready"]
    assert post("complete")["ready"]
    print("PASS Linux setup with HTTPS")


def smoke(binary, root):
    key = secrets.token_hex(32)
    master, slave = pty.openpty()
    env = dict(os.environ, F5_DATA_DIR=str(root / "server"), F5_ADMIN_KEY=key,
               F5_LAN_DISCOVERY="false", F5_VENDOR_CATALOG="false",
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"))
    client_env = dict(os.environ, XDG_STATE_HOME=str(root / "user"),
                      DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"))
    child = subprocess.Popen([binary, "--server"], cwd=root, env=env, stdout=slave, stdin=slave, stderr=slave)
    try:
        setup(master, child)
        bundle = root / "F5-Club-Updater.zip"
        for attempt in range(45):
            try:
                bundle.write_bytes(request("admin/bootstrap/bundle", key, {}, binary=True))
                break
            except urllib.error.HTTPError as error:
                if error.code != 409 or attempt == 44:
                    raise
                time.sleep(2)

        def run(*args):
            subprocess.run([binary, "--agent", "--once", *args], env=client_env, cwd=root, timeout=35, check=True)

        def station():
            stations = request("admin/agents", key)
            assert len(stations) == 1
            return stations[0]

        run("--enroll", bundle)
        bundle.unlink()
        pc = station()
        assert pc["serverHost"] and pc["online"] and not pc["serviceOnline"] and "Linux" in pc["snapshot"]["os"]
        assert pc["snapshot"]["devices"]
        assert pc["snapshot"]["linuxLightingCommands"] and pc["policyRgbReady"]
        assert not pc["remoteCommands"] and not pc["snapshot"]["maintenanceAllowed"]
        print("PASS Linux Agent HTTPS enrollment, devices and agent-only role")
        job = request(f"admin/agents/{pc['id']}/jobs/inventory", key, {})
        assert job["state"] == "queued"
        run()
        assert any(j["id"] == job["id"] and j["state"] == "completed" for j in station()["jobs"])
        print("PASS Linux Agent restart and inventory job")
    finally:
        if child.poll() is None:
            child.send_signal(signal.SIGINT)
            try:
                child.wait(timeout=12)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()
        os.close(slave)
        os.close(master)



def combined(binary, root):
    key = secrets.token_hex(32)
    user = root / "state"
    registration = user / "f5-deviceops/agent/station.json"
    env = dict(os.environ, XDG_STATE_HOME=str(user), F5_DATA_DIR=str(root / "server"),
               F5_ADMIN_KEY=key, F5_LAN_DISCOVERY="false", F5_VENDOR_CATALOG="false",
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"))
    previous = None
    for attempt in range(3):
        if attempt == 2:
            # Simulate interruption between the DB commit and the final atomic move.
            registration.rename(registration.with_name("station.local.pending"))
        master, slave = pty.openpty()
        child = subprocess.Popen([binary, "--both", "--headless"], cwd=root, env=env,
                                 stdout=slave, stdin=slave, stderr=slave)
        try:
            if not attempt:
                assert not registration.exists()
                setup(master, child)
            deadline = time.monotonic() + 60
            while child.poll() is None and time.monotonic() < deadline:
                try:
                    stations = request("admin/agents", key)
                    if len(stations) == 1 and stations[0]["online"] and registration.exists():
                        break
                except (urllib.error.URLError, ConnectionError):
                    pass
                time.sleep(0.5)
            else:
                raise RuntimeError("Combined launch must enroll the local station after setup without a ZIP")
            pc = stations[0]
            assert pc["serverHost"] and not pc["serviceOnline"] and "Linux" in pc["snapshot"]["os"]
            saved = registration.read_bytes()
            assert json.loads(saved)["id"] == pc["id"] and "serviceToken" not in json.loads(saved)
            assert registration.stat().st_mode & 0o777 == 0o600
            if previous is not None:
                assert previous == saved, "A relaunch changed the station identity"
            previous = saved
            print("PASS combined Linux host and agent", ("without ticket", "restart", "recovered interrupted registration")[attempt])
        finally:
            if child.poll() is None:
                child.send_signal(signal.SIGTERM)
                try:
                    child.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait()
            os.close(slave)
            os.close(master)
        assert child.returncode == 0, "Both roles should stop on SIGTERM"
    # Check that a different server cannot claim the registered agent.
    env["F5_DATA_DIR"] = str(root / "other")
    master, slave = pty.openpty()
    child = subprocess.Popen([binary, "--both", "--headless"], cwd=root, env=env,
                             stdout=slave, stdin=slave, stderr=slave)
    try:
        setup(master, child)
        time.sleep(3)
        assert registration.read_bytes() == previous
        assert request("admin/agents", key) == []
        print("PASS combined launch preserves a different server's registration")
    finally:
        if child.poll() is None:
            child.terminate()
            try:
                child.wait(timeout=15)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()
        os.close(slave)
        os.close(master)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("usage: python3 tests/linux_station.py <F5-DeviceOps-linux-x64>")
    executable = Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory() as work:
        env = dict(os.environ, F5_DATA_DIR=str(Path(work) / "unexpected"),
                   DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(Path(work) / "runtime"))
        help_text = subprocess.check_output([executable, "--help"], cwd=work, env=env, timeout=30, text=True)
        assert all(mode in help_text for mode in ("--agent", "--server", "--both")), "Roles missing from usage"
        for conflict in (["--server", "--agent"], ["--both", "--enroll", "no.zip"], ["--agnt"]):
            result = subprocess.run([executable, *conflict], cwd=work, env=env, timeout=10, capture_output=True)
            assert result.returncode != 0 and not Path(env["F5_DATA_DIR"]).exists()
        print("PASS Linux CLI role separation and invalid options")
        smoke(executable, Path(work))
    with tempfile.TemporaryDirectory() as work:
        combined(executable, Path(work))
