"""Verify three installer files and record CI provenance outside the release package."""
import argparse
import hashlib
import json
import os
import re
import struct
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def regular(path):
    return path.is_file() and not path.is_symlink() and not getattr(path, "is_junction", lambda: False)()


def installer_pe(path):
    with path.open("rb") as stream:
        if stream.read(2) != b"MZ":
            return False
        stream.seek(0x3c)
        raw = stream.read(4)
        if len(raw) != 4:
            return False
        offset = struct.unpack("<I", raw)[0]
        if not 64 <= offset <= path.stat().st_size - 6:
            return False
        stream.seek(offset)
        return stream.read(6) in (b"PE\x00\x00\x64\x86", b"PE\x00\x00\x4c\x01")


def verify(dist, version):
    require(re.fullmatch(r"\d{1,5}\.\d{1,5}\.\d{1,5}", version), "Invalid version")
    require(dist.is_dir() and not dist.is_symlink() and not getattr(dist, "is_junction", lambda: False)(), "Invalid dist")
    expected = {f"F5-DeviceOps-{version}-win-x64-{kind}.exe" for kind in ("Setup", "Updater", "Server")}
    manifest = dist / "SHA256SUMS.txt"
    require({p.name for p in dist.iterdir()} == expected | {manifest.name}, "Unexpected or missing package entry")
    require(regular(manifest) and manifest.stat().st_size <= 4096, "Invalid manifest")
    rows = {}
    for line in manifest.read_text(encoding="ascii").splitlines():
        match = re.fullmatch(r"([0-9a-fA-F]{64})  (.+)", line)
        require(match is not None, "Invalid checksum line")
        sha, name = match.groups()
        require(name in expected and name not in rows, "Unexpected or duplicate installer")
        path = dist / name
        require(regular(path) and installer_pe(path), f"Invalid Windows installer PE: {name}")
        require(digest(path) == sha.lower(), f"Checksum mismatch: {name}")
        rows[name] = {"name": name, "bytes": path.stat().st_size, "sha256": sha.lower()}
    require(set(rows) == expected, "Incomplete manifest")
    return [rows[n] for n in sorted(rows)]


def self_test():
    with tempfile.TemporaryDirectory() as temp:
        dist = Path(temp)
        version = "1.1.0"
        names = [f"F5-DeviceOps-{version}-win-x64-{kind}.exe" for kind in ("Setup", "Updater", "Server")]
        # Synthetic PE header, not an executable program.
        pe = b"MZ" + bytes(58) + struct.pack("<I", 64) + b"PE\x00\x00\x64\x86"
        for name in names:
            (dist / name).write_bytes(pe)
        # Inno Setup can use an x86 stub while carrying x64 application binaries.
        (dist / names[2]).write_bytes(pe[:-2] + b"\x4c\x01")
        manifest = dist / "SHA256SUMS.txt"
        valid = "".join(f"{digest(dist / name)}  {name}\n" for name in names)
        manifest.write_text(valid, encoding="ascii")
        require(len(verify(dist, version)) == 3, "Valid fixture rejected")
        def rejected():
            try:
                verify(dist, version)
            except ValueError:
                return
            raise AssertionError("Invalid fixture accepted")
        manifest.write_text(valid + valid.splitlines()[0] + "\n", encoding="ascii")
        rejected()
        manifest.write_text(valid, encoding="ascii")
        (dist / "unexpected.txt").write_text("fixture")
        rejected()
        (dist / "unexpected.txt").unlink()
        (dist / names[0]).write_bytes(pe + b"x")
        rejected()
        (dist / names[0]).write_bytes(b"not PE")
        rejected()
        (dist / names[0]).write_bytes(pe)
        (dist / names[1]).unlink()
        rejected()
    print("PASS: exact three-package inventory, Windows PE headers and checksum failures")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--dist", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return
    require(args.dist is not None and args.output is not None, "Expected dist and output")
    root = Path(__file__).resolve().parents[1]
    require(not args.output.resolve().is_relative_to(args.dist.resolve()), "Provenance must remain outside dist")
    version = ET.parse(root / "Directory.Build.props").findtext(".//Version")
    sha = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=root, text=True).strip()
    require(re.fullmatch(r"[a-f0-9]{40}", sha) and sha == os.environ.get("GITHUB_SHA"), "Unexpected checkout")
    run = os.environ.get("GITHUB_RUN_ID", "")
    attempt = os.environ.get("GITHUB_RUN_ATTEMPT", "")
    require(run.isdecimal() and attempt.isdecimal(), "Missing CI identity")
    files = verify(args.dist, version)
    record = {
        "schema": 1, "version": version, "sourceSha": sha,
        "runId": run, "runAttempt": attempt,
        "event": os.environ.get("GITHUB_EVENT_NAME"), "ref": os.environ.get("GITHUB_REF"),
        "installerFiles": files, "manifestSha256": digest(args.dist / "SHA256SUMS.txt"),
        "physicalAcceptance": False, "authenticodeVerified": False,
        "note": "Windows job package check only; verify completed full CI and exact integration push before pilot."
    }
    args.output.write_text(json.dumps(record, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print("PASS: three verified installer files, CI provenance recorded separately")


if __name__ == "__main__":
    main()
