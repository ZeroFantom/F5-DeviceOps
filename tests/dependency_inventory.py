"""CI evidence: resolved NuGet graph, package license metadata and published binary inventory.

Not a complete SBOM or a determination of redistribution rights. No cache paths,
feed URLs, environment variables, package source credentials or license conclusions
are included in the exported evidence.
"""
import argparse
import hashlib
import json
import re
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

PARTS = ("Server", "Agent", "Service", "Updater")
PACKAGE_ID = re.compile(r"[A-Za-z0-9_.-]+")
VERSION = re.compile(r"[A-Za-z0-9.+-]+")
NOTICE = re.compile(r"^(?:licen[cs]e|copying|notice|third[-_. ]?party(?:[-_. ]?notices)?)(?:[._-].*)?$", re.I)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def package_parts(identity):
    name, separator, version = identity.partition("/")
    require(separator and PACKAGE_ID.fullmatch(name) and VERSION.fullmatch(version)
            and name not in (".", "..") and version not in (".", ".."), "Invalid package identity")
    return name, version


def license_metadata(identity, folders):
    name, version = package_parts(identity)
    result = {"licenseType": None, "license": None, "noticeFiles": [], "status": "missing-package"}
    for folder in folders:
        root = Path(folder) / name.lower() / version.lower()
        nuspec = root / (name.lower() + ".nuspec")
        if not nuspec.is_file():
            continue
        xml = ET.parse(nuspec).getroot()
        metadata = xml.find("{*}metadata")
        require(metadata is not None, "Invalid NuGet metadata: " + identity)
        require((metadata.findtext("{*}id") or "").lower() == name.lower(), "NuGet identity mismatch: " + identity)
        license_node = metadata.find("{*}license")
        if license_node is not None:
            result["licenseType"] = license_node.get("type")
            result["license"] = (license_node.text or "").strip() or None
        # A legacy URL is recorded as a status only, not followed or exported.
        result["legacyLicenseUrlPresent"] = bool(metadata.findtext("{*}licenseUrl"))
        files = set()
        for file in root.iterdir():
            if file.is_file() and not file.is_symlink() and NOTICE.fullmatch(file.name):
                files.add(file)
        if result["licenseType"] == "file" and result["license"]:
            relative = Path(result["license"].replace("\\", "/"))
            if not relative.is_absolute() and ".." not in relative.parts:
                candidate = root / relative
                if candidate.is_file() and not candidate.is_symlink() and candidate.resolve().is_relative_to(root.resolve()):
                    files.add(candidate)
        for file in sorted(files, key=lambda p: p.relative_to(root).as_posix()):
            result["noticeFiles"].append({"name": file.relative_to(root).as_posix(),
                                          "bytes": file.stat().st_size, "sha256": digest(file)})
        result["status"] = "metadata-found" if result["license"] else "license-metadata-missing"
        if result["licenseType"] == "file" and (not result["license"] or not any(
                n["name"].casefold() == result["license"].replace("\\", "/").casefold()
                for n in result["noticeFiles"])):
            result["status"] = "license-file-missing"
        return result
    return result


def component(root, part):
    project = root / "src" / ("F5." + part)
    output = root / "out" / part.lower()
    assets = read_json(project / "obj" / "project.assets.json")
    deps = read_json(output / ("F5." + part + ".deps.json"))
    target = deps["runtimeTarget"]["name"]
    require(target.endswith("/win-x64") and target in deps["targets"], "Expected published win-x64 target")
    candidates = [k for k in assets["targets"] if k.endswith("/win-x64")]
    require(len(candidates) == 1, "Expected exactly one restored win-x64 target")
    graph = assets["targets"][candidates[0]]
    published = deps["targets"][target]
    identities = {k for k, v in graph.items() if v.get("type") == "package"}
    identities.update(k for k in published if deps["libraries"].get(k, {}).get("type") == "package")
    direct = {name.casefold() for framework in assets.get("project", {}).get("frameworks", {}).values()
              for name in framework.get("dependencies", {})}
    packages = []
    for identity in sorted(identities, key=str.casefold):
        name, version = package_parts(identity)
        entry = published.get(identity, {})
        restored = graph.get(identity, {})
        packages.append({"id": name, "version": version,
                         "directReference": name.casefold() in direct,
                         "inRestoreGraph": identity in graph, "inPublishedDeps": identity in published,
                         "dependencies": restored.get("dependencies", entry.get("dependencies", {})),
                         "runtimeAssetCount": sum(len(entry.get(k, {})) for k in ("runtime", "native", "runtimeTargets")),
                         **license_metadata(identity, assets.get("packageFolders", {}).keys())})
    binaries = []
    for path in sorted(output.rglob("*"), key=lambda p: p.relative_to(output).as_posix()):
        if path.is_file() and path.suffix.lower() in (".dll", ".exe"):
            require(not path.is_symlink() and path.resolve().is_relative_to(output.resolve()), "Linked output binary")
            binaries.append({"name": path.relative_to(output).as_posix(), "bytes": path.stat().st_size, "sha256": digest(path)})
    require(binaries and (output / ("F5." + part + ".exe")).is_file(), "Missing published component")
    # SDK runtime packs may appear in deps as non-package runtimepack libraries.
    runtime_packs = sorted(k for k, v in deps["libraries"].items()
                           if v.get("type") == "runtimepack" or k.lower().startswith("runtimepack."))
    return {"component": part, "restoreTarget": candidates[0], "runtimeTarget": target,
            "packages": packages, "runtimePacks": runtime_packs, "binaries": binaries}


def self_test():
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        project = root / "src/F5.Agent/obj"
        project.mkdir(parents=True)
        output = root / "out/agent"
        output.mkdir(parents=True)
        cache = root / "private-cache"
        package = cache / "demo" / "1.0.0"
        package.mkdir(parents=True)
        (package / "demo.nuspec").write_text(
            '<package><metadata><id>Demo</id><version>1.0.0</version><license type="file">LICENSE.txt</license></metadata></package>',
            encoding="utf-8")
        (package / "LICENSE.txt").write_text("Synthetic license fixture", encoding="utf-8")
        (project / "project.assets.json").write_text(json.dumps({
            "targets": {"net10.0/win-x64": {"Demo/1.0.0": {"type": "package", "dependencies": {"Other": "2.0.0"}},
                                           "Other/2.0.0": {"type": "package"}}},
            "packageFolders": {str(cache): {}}}), encoding="utf-8")
        target = ".NETCoreApp,Version=v10.0/win-x64"
        (output / "F5.Agent.deps.json").write_text(json.dumps({
            "runtimeTarget": {"name": target},
            "targets": {target: {"Demo/1.0.0": {"runtime": {"Demo.dll": {}}}}},
            "libraries": {"Demo/1.0.0": {"type": "package"}, "runtimepack.Test/10.0.0": {"type": "runtimepack"}}}), encoding="utf-8")
        (output / "F5.Agent.exe").write_bytes(b"fixture")
        record = component(root, "Agent")
        first, second = record["packages"]
        require(first["status"] == "metadata-found" and first["noticeFiles"][0]["sha256"] == digest(package / "LICENSE.txt"),
                "Missing license evidence")
        require(second["status"] == "missing-package" and not second["inPublishedDeps"], "Missing package must remain unresolved")
        require(record["runtimePacks"] == ["runtimepack.Test/10.0.0"] and len(record["binaries"]) == 1, "Missing runtime evidence")
        require("private-cache" not in json.dumps(record), "Private cache location exported")
        (package / "LICENSE.txt").unlink()
        require(license_metadata("Demo/1.0.0", [cache])["status"] == "license-file-missing", "Missing license file hidden")
    print("PASS: dependency graph, missing licenses, runtime pack and binary evidence")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return
    require(args.output is not None, "Expected output")
    root = Path(__file__).resolve().parents[1]
    require(not args.output.resolve().is_relative_to(root / "out"), "Evidence must not modify published binaries")
    sha = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=root, text=True).strip()
    require(re.fullmatch(r"[a-f0-9]{40}", sha), "Invalid checkout identity")
    components = [component(root, part) for part in PARTS]
    report = {"schema": 1, "sourceSha": sha, "licenseAcceptance": False, "components": components,
              "limitations": "Metadata and binary inventory only. Review original license text, runtime packs, native and other assets separately."}
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print("Recorded dependency and binary evidence for", len(components), "components; license review remains open")


if __name__ == "__main__":
    main()
