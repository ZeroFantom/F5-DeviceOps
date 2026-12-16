"""Package the verified Windows station kit and web UI inside the Linux x64 server."""
import argparse
import hashlib
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile


ROOT = Path(__file__).resolve().parents[1]
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version")
if not VERSION or not re.fullmatch(r"\d{1,5}\.\d{1,5}\.\d{1,5}", VERSION):
    raise ValueError("Invalid version")
INSTALLER = f"station-installer/F5-DeviceOps-{VERSION}-win-x64-Updater.exe"


def sums(root, names):
    rows = []
    for name in names:
        with (root / name).open("rb") as stream:
            rows.append(f"{hashlib.file_digest(stream, 'sha256').hexdigest()}  {name}\n")
    return "".join(rows).encode("ascii")


def validate(root):
    # This directory crosses jobs. Never embed workstation settings or links.
    allowed = {"station-bundle.zip", "updater-bundle.zip", INSTALLER,
               "linux-assets.sha256", "LICENSE-PolyForm.txt", "LICENSE-MIT.txt", "COMMERCIAL-LICENSE.md"}
    for path in root.rglob("*"):
        if path.is_symlink() or (getattr(path.stat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
            raise ValueError(f"Linked asset: {path}")
        if path.is_dir():
            continue
        name = path.relative_to(root).as_posix()
        if name not in allowed and not name.startswith("wwwroot/"):
            raise ValueError(f"Unexpected asset: {name}")
    if not all((root / name).is_file() for name in allowed):
        raise ValueError("Incomplete Linux server assets")
    if (root / "linux-assets.sha256").read_bytes() != sums(root, [INSTALLER, "station-bundle.zip", "updater-bundle.zip"]):
        raise ValueError("Windows kit checksums do not match")
    web = root / "wwwroot"
    if f'data-release="{VERSION}"' not in (web / "index.html").read_text(encoding="utf-8-sig"):
        raise ValueError("Web release mismatch")
    if (web / "app.js").exists() or (web / "telegram").exists() or not (web / "react/THIRD-PARTY-NOTICES.txt").is_file():
        raise ValueError("Expected production web build")


def stage(out, assets):
    # Call only after Package-Windows.ps1 has validated the full publish inventory.
    assets.mkdir(parents=True, exist_ok=False)
    shutil.copytree(out / "server/wwwroot", assets / "wwwroot", symlinks=True)
    (assets / "station-installer").mkdir()
    shutil.copyfile(out / INSTALLER, assets / INSTALLER)
    shutil.copyfile(out / "server/station-bundle.zip", assets / "station-bundle.zip")
    shutil.copyfile(ROOT / "LICENSE", assets / "LICENSE-PolyForm.txt")
    shutil.copyfile(ROOT / "docs/legal/LICENSE-MIT.txt", assets / "LICENSE-MIT.txt")
    shutil.copyfile(ROOT / "docs/legal/commercial.md", assets / "COMMERCIAL-LICENSE.md")
    if not (out / "updater/F5.Updater.exe").is_file():
        raise ValueError("Missing Windows Updater")
    with zipfile.ZipFile(assets / "updater-bundle.zip", "x", zipfile.ZIP_DEFLATED, compresslevel=1) as archive:
        for path in sorted((out / "updater").rglob("*")):
            if path.is_file():
                archive.write(path, path.relative_to(out).as_posix())
    (assets / "linux-assets.sha256").write_bytes(sums(assets, [INSTALLER, "station-bundle.zip", "updater-bundle.zip"]))
    validate(assets)


def build(assets, dist):
    validate(assets)
    dist.mkdir(parents=True, exist_ok=False)
    names = []
    for project, role in (("F5.Server", "Server"), ("F5.LinuxAgent", "Agent")):
        with tempfile.TemporaryDirectory(prefix="f5-linux-") as work:
            output = Path(work) / "publish"
            flags = (["-p:StaticWebAssetsEnabled=false", "-p:IncludeAllContentForSelfExtract=true",
                      f"-p:LinuxAssetsRoot={assets.resolve()}"] if role == "Server" else [])
            subprocess.run([
                "dotnet", "publish", ROOT / "src" / project / (project + ".csproj"),
                "-c", "Release", "-r", "linux-x64", "--self-contained", "true",
                "--artifacts-path", Path(work) / "artifacts", "-o", output,
                "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
                "-p:EnableCompressionInSingleFile=true", "-p:DebugType=none", *flags,
            ], check=True)
            files = list(output.iterdir())
            binary = output / project
            if files != [binary] or not binary.is_file() or binary.is_symlink():
                raise ValueError(f"Expected single {project} executable, found {files}")
            with binary.open("rb") as stream:
                header = stream.read(20)
                if header[:6] != b"\x7fELF\x02\x01" or header[18:20] != b"\x3e\x00":
                    raise ValueError(f"Not a Linux x64 executable: {project}")
            name = f"F5-DeviceOps-{VERSION}-linux-x64-{role}"
            shutil.copyfile(binary, dist / name)
            (dist / name).chmod(0o755)
            names.append(name)
    (dist / "SHA256SUMS.txt").write_bytes(sums(dist, names))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    command = parser.add_mutually_exclusive_group(required=True)
    command.add_argument("--stage-from", type=Path, help="Validated Windows out/ directory")
    command.add_argument("--dist", type=Path, help="New Linux release directory")
    parser.add_argument("--assets", required=True, type=Path, help="Staged Linux server assets")
    args = parser.parse_args()
    if args.stage_from:
        stage(args.stage_from, args.assets)
    else:
        build(args.assets, args.dist)
