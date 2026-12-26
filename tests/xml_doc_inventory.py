"""Inventory compiler-produced XML docs and CS1591 warnings (public API only).
Internal/private symbols without documentation are NOT counted by CS1591.
No estimated coverage percentage: documented XML includes nonpublic symbols.
"""
from pathlib import Path
from collections import defaultdict, Counter
import argparse
import json
import re
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROJECTS = ["F5.Shared", "F5.Server", "F5.Agent", "F5.Service", "F5.Updater"]
# Prefixes refer to compiler documentation IDs, not approximate source matches.
REQUIRED = {
    "F5.Shared": ["M:F5.Shared.DurableJobJournal.Run(", "M:F5.Shared.LocalTransport.Read``1(", "M:F5.Shared.LocalTransport.Write``1("],
    "F5.Server": ["M:Store.Auth(", "M:Store.Poll(", "M:Store.Complete(", "M:StationRecommendations.Evaluate("],
    "F5.Agent": ["M:F5.AgentInternal.GuestUiaIsolation.VerifyGame(", "M:F5.AgentInternal.GuestUiaIsolation.Worker(",
                 "M:F5.AgentInternal.GuestNoticeDisplay.SetSession(", "M:F5.AgentInternal.GuestNoticeDisplay.UpdateInput(",
                 "M:F5.AgentInternal.GuestNoticeInputGuard.Start(", "M:F5.AgentInternal.GuestNoticeInputGuard.Run(",
                 "M:F5.AgentInternal.NoticeDesktop.IsOwnForegroundVisible(", "M:F5.AgentInternal.NoticeDesktop.IsCurrentAsync("],
    "F5.Service": ["M:ServiceTransport.Load(", "M:ServiceTransport.Validate(", "M:ServiceTransport.Post("],
    "F5.Updater": ["M:Package.Verify(", "M:Package.Extract(", "M:Package.RequireComponent("],
}
SUMMARY_ONLY = {
    "F5.Shared": ["P:F5.Shared.NetworkBadges.LangameVpnByIp"],
    "F5.Agent": ["M:F5.AgentInternal.GuestNoticeDisplay.Show", "M:F5.AgentInternal.NoticeDesktop.ForegroundMonitorPoint"],
}
def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--log", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    warnings = defaultdict(set)
    # MSBuild emits each warning again in its summary. De-duplicate locations per owning project.
    for line in args.log.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        if "warning CS1591:" not in line:
            continue
        match = re.search(r"^\s*(.*?)\((\d+),(\d+)\)\s*:\s*warning CS1591:.*?\[([^\]]+\.csproj)\]", line)
        if match:
            source, row, column, project = match.groups()
            name = Path(project.replace("\\", "/")).stem
            source = source.replace("\\", "/")
            if "/src/" in source:
                source = "src/" + source.split("/src/", 1)[1]
            warnings[name].add((source, int(row), int(column)))
        else:
            warnings["unparsed"].add((line.strip(), 0, 0))
    report = {}
    for project in PROJECTS:
        files = sorted((ROOT / "src" / project / "bin" / "Release").glob("*/" + project + ".xml"))
        assert len(files) == 1, (project, "Expected exactly one compiler XML file", files)
        xml = ET.parse(files[0])
        members = xml.findall("./members/member")
        assert members, (project, "Compiler XML is empty")
        ids = {m.attrib["name"]: m for m in members}
        required = {}
        for prefix in REQUIRED[project]:
            found = [m for name, m in ids.items() if name.startswith(prefix)]
            assert len(found) == 1 and found[0].find("summary") is not None, (project, prefix, "Missing critical summary")
            assert found[0].find("param") is not None, (project, prefix, "Missing parameter documentation")
            required[prefix] = found[0].attrib["name"]
        for name in SUMMARY_ONLY.get(project, []):
            member = ids.get(name)
            assert member is not None and member.find("summary") is not None, (project, name, "Missing critical summary")
            required[name] = name
        assert not warnings[project], (project, "Undocumented public compiler-visible API", sorted(warnings[project]))
        tags = Counter(tag.tag for m in members for tag in m if tag.tag in
                       {"summary", "param", "typeparam", "returns", "exception", "remarks"})
        report[project] = {"documented_members": len(members), "tags": dict(tags),
                           "missing_public_locations": len(warnings[project]),
                           "missing_public": sorted(warnings[project]), "required_contracts": required}
    report["limitations"] = "CS1591 covers compiler-visible public API only; XML member counts include internal and private symbols. Shared linked sources can appear in more than one assembly. No coverage percentage is inferred."
    report["unparsed_warning_count"] = len(warnings["unparsed"])
    assert not warnings["unparsed"], ("Unparsed CS1591 warnings", sorted(warnings["unparsed"]))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({p: {k: v for k, v in report[p].items() if k not in ("missing_public", "required_contracts")} for p in PROJECTS}, ensure_ascii=False))
if __name__ == "__main__":
    main()
