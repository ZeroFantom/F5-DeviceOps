"""Verify the standalone Server installer and record CI provenance outside the release package."""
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
    expected = {f"F5-DeviceOps-{version}-win-x64-Server.exe"}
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



def verify_download(dist, provenance, expected_sha, expected_run, expected_attempt, expected_ref):
    """Match downloaded files to independently selected, completed push CI."""
    require(re.fullmatch(r"[a-f0-9]{40}", expected_sha), "Expected full commit SHA")
    require(re.fullmatch(r"[1-9][0-9]*", expected_run) and re.fullmatch(r"[1-9][0-9]*", expected_attempt), "Invalid expected CI identity")
    require(expected_ref.startswith("refs/heads/"), "Expected branch ref")
    require(regular(provenance) and 0 < provenance.stat().st_size <= 32768, "Invalid provenance file")
    def unique(pairs):
        result = {}
        for key, value in pairs:
            require(key not in result, "Duplicate provenance property")
            result[key] = value
        return result
    record = json.loads(provenance.read_text(encoding="utf-8"), object_pairs_hook=unique)
    require(isinstance(record, dict) and record.get("schema") == 1, "Invalid provenance schema")
    require(record.get("sourceSha") == expected_sha and record.get("runId") == expected_run and
            record.get("runAttempt") == expected_attempt and record.get("event") == "push" and
            record.get("ref") == expected_ref, "Provenance does not match selected push CI")
    require(isinstance(record.get("version"), str), "Missing release version")
    files = verify(dist, record["version"])
    require(record.get("installerFiles") == files, "Installer inventory differs from provenance")
    require(record.get("manifestSha256") == digest(dist / "SHA256SUMS.txt"), "Manifest differs from provenance")
    require(record.get("physicalAcceptance") is False and record.get("authenticodeVerified") is False,
            "Unexpected acceptance/signature claim")
    return files


def self_test():
    with tempfile.TemporaryDirectory() as temp:
        dist = Path(temp)
        version = "1.1.0"
        base = f"F5-DeviceOps-{version}-win-x64"
        name = f"{base}-Server.exe"
        # Synthetic PE header, not an executable program.
        pe = b"MZ" + bytes(58) + struct.pack("<I", 64) + b"PE\x00\x00\x64\x86"
        manifest = dist / "SHA256SUMS.txt"
        (dist / name).write_bytes(pe)
        manifest.write_text(f"{digest(dist / name)}  {name}\n", encoding="ascii")
        require(len(verify(dist, version)) == 1, "Valid x64 fixture rejected")
        # Inno Setup can use an x86 stub while carrying x64 application binaries.
        (dist / name).write_bytes(pe[:-2] + b"\x4c\x01")
        valid = f"{digest(dist / name)}  {name}\n"
        manifest.write_text(valid, encoding="ascii")
        require(len(verify(dist, version)) == 1, "Valid fixture rejected")
        with tempfile.TemporaryDirectory() as metadata:
            provenance = Path(metadata) / "pilot-provenance.json"
            expected_sha = "a" * 40
            expected_ref = "refs/heads/feat/software-game-manager"
            record = {"schema": 1, "version": version, "sourceSha": expected_sha,
                      "runId": "123", "runAttempt": "1", "event": "push", "ref": expected_ref,
                      "installerFiles": verify(dist, version), "manifestSha256": digest(manifest),
                      "physicalAcceptance": False, "authenticodeVerified": False}
            provenance.write_text(json.dumps(record), encoding="utf-8")
            require(len(verify_download(dist, provenance, expected_sha, "123", "1", expected_ref)) == 1,
                    "Valid download rejected")
            for changed in ({"sourceSha": "b" * 40}, {"runAttempt": "2"}, {"event": "pull_request"},
                            {"ref": "refs/heads/main"}, {"manifestSha256": "0" * 64}, {"physicalAcceptance": True}):
                provenance.write_text(json.dumps(record | changed), encoding="utf-8")
                try:
                    verify_download(dist, provenance, expected_sha, "123", "1", expected_ref)
                except ValueError:
                    continue
                raise AssertionError("Mismatched provenance accepted")

        def rejected():
            try:
                verify(dist, version)
            except ValueError:
                return
            raise AssertionError("Invalid fixture accepted")
        manifest.write_text(valid + valid.splitlines()[0] + "\n", encoding="ascii")
        rejected()
        manifest.write_text(valid, encoding="ascii")
        for extra in ("unexpected.txt", f"{base}-Updater.exe", f"{base}-Setup.exe", f"{base}-portable.zip"):
            (dist / extra).write_bytes(pe)
            rejected()
            (dist / extra).unlink()
        (dist / name).write_bytes(pe + b"x")
        rejected()
        (dist / name).write_bytes(b"not PE")
        manifest.write_text(f"{digest(dist / name)}  {name}\n", encoding="ascii")
        rejected()
        (dist / name).unlink()
        rejected()
    print("PASS: Server-only inventory, Windows PE headers and checksum failures")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--dist", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--verify-download", type=Path, metavar="PROVENANCE")
    parser.add_argument("--expected-sha")
    parser.add_argument("--expected-run")
    parser.add_argument("--expected-attempt")
    parser.add_argument("--expected-ref")

    args = parser.parse_args()
    if args.self_test:
        self_test()
        return
    if args.verify_download is not None:
        require(args.dist is not None and all((args.expected_sha, args.expected_run, args.expected_attempt, args.expected_ref)),
                "Expected dist and independently selected CI identity")
        verify_download(args.dist, args.verify_download, args.expected_sha, args.expected_run, args.expected_attempt, args.expected_ref)
        print("PASS: downloaded package matches selected CI provenance; verify GitHub CI success independently")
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
    print("PASS: verified Server installer, CI provenance recorded separately")


if __name__ == "__main__":
    main()
