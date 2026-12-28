"""Инвентаризация буквальных Minimal API маршрутов; не заменяет проверку runtime."""
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SERVER = ROOT / "src/F5.Server"
METHODS = {"get", "post", "put", "delete", "patch", "head", "options"}
spec = json.loads((SERVER / "wwwroot/openapi.json").read_text(encoding="utf-8-sig"))
assert spec["openapi"].startswith("3.")
import xml.etree.ElementTree as ET
assert spec["info"]["version"] == ET.parse(ROOT / "Directory.Build.props").findtext("./PropertyGroup/Version"), "Unexpected API version"

def normalize(path):
    return re.sub(r"\{([^}:]+):[^}]+\}", r"{\1}", path)

documented = {}
for path, operations in spec["paths"].items():
    for method, operation in operations.items():
        if method not in METHODS:
            continue
        assert operation.get("summary"), (method, path, "missing summary")
        assert operation.get("responses"), (method, path, "missing responses")
        documented[(method, normalize(path))] = operation

protocol_source = (ROOT / "src/F5.Shared/Configuration/DeviceOpsDefaults.cs").read_text()
protocol = dict(re.findall(r'public const string (\w+) = "([^"]+)";', protocol_source))
assert protocol["Admin"] == "/api/v1/admin"
assert protocol["Service"] == "/api/v1/service/{id}" and protocol["Agent"] == "/api/v1/agent/{id}"
registered = {}
unresolved = []
for file in sorted(SERVER.rglob("*.cs")):
    if {"obj", "bin"} & set(file.relative_to(SERVER).parts):
        continue
    source = file.read_text(encoding="utf-8-sig")
    groups = {"app": "", **{name.lower(): protocol[name] for name in ("Admin", "Agent", "Service", "Setup")}}
    source = re.sub(r'(\.Map(?:Group|Get)\()(?:(?:F5\.Shared\.)?DeviceOpsDefaults\.)?Protocol\.(\w+)(?=,|\))',
                    lambda match: match[1] + json.dumps(protocol[match[2]]), source)
    for child, parent, prefix in re.findall(r'\b(\w+)\s*=\s*(\w+)\.MapGroup\("([^"]+)"\)', source):
        if parent in groups:
            groups[child] = groups[parent] + prefix
    for group, method, path in re.findall(
            r'\b(\w+)\.Map(Get|Post|Put|Delete|Patch|Head|Options)\s*\(\s*"([^"]+)"', source):
        if group not in groups:
            unresolved.append((file.name, group, method, path))
            continue
        path = normalize(groups[group] + path)
        if path.startswith("/api/"):
            registered.setdefault((method.lower(), path), set()).add(file.name)

required = {
    ("get", "/api/health"), ("get", "/api/openapi.json"),
    ("get", "/api/v1/admin/diagnostics/errors"), ("get", "/api/v1/admin/diagnostics/workers"),
    ("get", "/api/v1/admin/diagnostics/stations"),
    ("get", "/api/v1/admin/diagnostics/recommendations/{id}"),
    ("get", "/api/v1/admin/guest-support/internet"), ("post", "/api/v1/admin/guest-support/internet"),
    ("post", "/api/v1/service/{id}/guest-internet"),
    ("get", "/api/v1/admin/storage/defaults"), ("post", "/api/v1/admin/storage/default"),
    ("delete", "/api/v1/admin/storage"), ("get", "/api/v1/service/{id}/management-address")
}
for inventory in (registered, documented):
    assert not any('telegram' in path or 'langame-vpn' in path or '/admin/accounts/invitations' in path
                   for _,path in inventory), "Removed integration exposed"
assert required <= registered.keys(), "Required runtime route absent from static inventory"
assert required <= documented.keys(), "Required OpenAPI operation absent"
for key in required:
    assert "500" in documented[key]["responses"], (key, "missing unexpected error contract")

print(f"Registered literal API operations: {len(registered)}")
print(f"OpenAPI operations: {len(documented)}")
print(f"Matched operations: {len(registered.keys() & documented.keys())}")
print(f"Operations without description: {sum(not op.get('description') for op in documented.values())}")
print("\nUndocumented literal routes (manual review required):")
for method, path in sorted(registered.keys() - documented.keys()):
    print(f"  {method.upper():6} {path}  [{', '.join(sorted(registered[(method, path)]))}]")
print("\nDocumented routes not resolved by static scanner (not proof of removal):")
for method, path in sorted(documented.keys() - registered.keys()):
    print(f"  {method.upper():6} {path}")
print("\nUnresolved route groups:")
for entry in unresolved:
    print("  " + " ".join(entry))

# Strict gate for literal REST declarations. Dynamic routes and response semantics
# still require runtime tests; this is not a complete OpenAPI validator.
missing = registered.keys() - documented.keys()
assert not missing, "Undocumented literal REST operations: " + repr(sorted(missing))
assert not unresolved, "Unresolved route groups: " + repr(unresolved)
for key in registered.keys():
    op = documented[key]
    assert "500" in op["responses"], (key, "missing 500 contract")
    if key[1].startswith("/api/v1/admin/"):
        assert op.get("security"), (key, "missing administrative security description")

# Refactoring guard: modules must register routes in the existing admin group.
for prefix, source in [("/api/v1/admin/diagnostics/", "DiagnosticEndpoints.cs"),
                       ("/api/v1/admin/network-traffic", "TelemetryEndpoints.cs"),
                       ("/api/v1/admin/software/baselines", "TelemetryEndpoints.cs")]:
    matches = [files for (_, path), files in registered.items() if path.startswith(prefix)]
    assert matches and all(files == {source} for files in matches), (prefix, "unexpected route owner")

# Validate local schema references and require explicit payloads for reviewed operations.
def schema_refs(value):
    if isinstance(value, dict):
        if "$ref" in value:
            yield value["$ref"]
        for child in value.values():
            yield from schema_refs(child)
    elif isinstance(value, list):
        for child in value:
            yield from schema_refs(child)
for reference in schema_refs(spec):
    if reference.startswith("#/components/schemas/"):
        assert reference.split("/")[-1] in spec["components"]["schemas"], reference
reviewed = [["get","/api/v1/admin/agents/{id}/hardware"],["post","/api/v1/service/{id}/hardware"],["post","/api/v1/admin/agents/{id}/hardware/component-baseline"],["post","/api/v1/admin/agents/{id}/hardware/peripheral-baseline"],["get","/api/v1/admin/agents/{id}/software"],["get","/api/v1/admin/software/baselines"],["post","/api/v1/admin/software/baselines"],["post","/api/v1/service/{id}/software"],["get","/api/v1/agent/{id}/software"],["post","/api/v1/agent/{id}/admin-pin/software"],["get","/api/v1/admin/network-traffic"],["get","/api/v1/admin/network-traffic/{id}"],["post","/api/v1/service/{id}/network-traffic"],["get","/api/v1/admin/network-traffic/{id}/limit"],["post","/api/v1/admin/network-traffic/{id}/limit"],["get","/api/v1/admin/analytics"],["get","/api/v1/admin/diagnostics/workers"],["get","/api/v1/admin/diagnostics/errors"],["get","/api/v1/admin/diagnostics/stations"],["get","/api/v1/admin/diagnostics/recommendations/{id}"]]
for method, path in reviewed:
    op = documented[(method,path)]
    if "200" in op["responses"]:
        assert op["responses"]["200"]["content"]["application/json"]["schema"], (method,path)
    if method == "post":
        assert op["requestBody"]["content"]["application/json"]["schema"], (method,path)
    for code in ("204",):
        if code in op["responses"]:
            assert "content" not in op["responses"][code], (method,path,code)
print("Reviewed typed operations:", len(reviewed))
print("Named schemas:", len(spec["components"]["schemas"]))

# Events are acknowledged without a payload, never a JSON HTTP 200.
for route in ['/api/v1/agent/{id}/events','/api/v1/service/{id}/events','/api/v1/service/{id}/component-events/{source}']:
    op = documented[('post', route)]
    assert '200' not in op['responses'] and 'content' not in op['responses']['204']
    assert op['requestBody']['content']['application/json']['schema'] and op['security']
