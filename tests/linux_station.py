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
    password = secrets.token_urlsafe(27)
    post("owner", login="qauser", name="QA User", password=password, repeatPassword=password, existing=False)
    pin = str(secrets.randbelow(90000000) + 10000000)
    post("pin", pin=pin, repeatPin=pin)
    post("nas/verify")
    assert post("check")["ready"]
    assert post("complete")["ready"]
    print("PASS Linux setup with HTTPS")


def smoke(server, agent, root):
    key = secrets.token_hex(32)
    master, slave = pty.openpty()
    env = dict(os.environ, F5_DATA_DIR=str(root / "server"), F5_ADMIN_KEY=key,
               F5_LAN_DISCOVERY="false", F5_VENDOR_CATALOG="false",
               DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"))
    client_env = dict(os.environ, XDG_STATE_HOME=str(root / "user"),
                      DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(root / "runtime"))
    child = subprocess.Popen([server], cwd=root, env=env, stdout=slave, stdin=slave, stderr=slave)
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
            subprocess.run([agent, "--once", *args], env=client_env, cwd=root, timeout=35, check=True)

        def station():
            stations = request("admin/agents", key)
            assert len(stations) == 1
            return stations[0]

        run("--enroll", bundle)
        bundle.unlink()
        pc = station()
        assert pc["serverHost"] and pc["online"] and not pc["serviceOnline"] and "Linux" in pc["snapshot"]["os"]
        assert pc["snapshot"]["devices"]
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


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("usage: python3 tests/linux_station.py <Server> <Agent>")
    with tempfile.TemporaryDirectory() as work:
        smoke(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), Path(work))
