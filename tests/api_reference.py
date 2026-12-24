"""Contract checks shared by the embedded reference and external OpenAPI readers."""
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = json.loads((ROOT / "src/F5.Server/wwwroot/openapi.json").read_text(encoding="utf-8"))
schemas = spec["components"]["schemas"]
schemes = spec["components"]["securitySchemes"]
groups = {tag["name"] for tag in spec["tags"]}
seen = set()
examples = 0


def check_references(node):
    """External documents and missing local references cannot be displayed offline."""
    if isinstance(node, dict):
        if "$ref" in node:
            ref = node["$ref"]
            assert ref.startswith("#/components/schemas/") and ref.split("/")[-1] in schemas, ref
        for value in node.values():
            check_references(value)
    elif isinstance(node, list):
        for value in node:
            check_references(value)


check_references(spec)
for name, schema in schemas.items():
    assert schema.get("description", "").strip(), name
for path, operations in spec["paths"].items():
    for method, operation in operations.items():
        key = method, path
        identifier = operation["operationId"]
        assert identifier and identifier not in seen, key
        seen.add(identifier)
        assert operation["description"].strip() and operation["x-access"].strip(), key
        assert operation["tags"] and set(operation["tags"]) <= groups, key
        assert all(set(rule) <= schemes.keys() for rule in operation["security"]), key
        params = operation.get("parameters", [])
        assert len(params) == len({(p["in"], p["name"]) for p in params}), key
        assert all(p["description"].strip() and p["schema"] for p in params), key
        assert {p["name"] for p in params if p["in"] == "path" and p["required"]} == set(re.findall(r"\{([^}]+)\}", path)), key
        assert all("content" not in response for status, response in operation["responses"].items() if status == "204"), key
        for payload in [operation.get("requestBody", {}), *operation["responses"].values()]:
            for media in payload.get("content", {}).values():
                if "example" in media:
                    assert media.get("schema"), key
                    examples += 1

health = spec["paths"]["/api/health"]["get"]
assert health["responses"]["200"]["content"]["application/json"]["example"]["version"] == spec["info"]["version"]
assert spec["paths"]["/api/v1/agent/{id}/admin-pin/verify"]["post"]["security"]
assert spec["paths"]["/api/v1/agent/{id}/process-view"]["post"]["security"]
assert examples >= 15, "Reference lost representative examples"
print(f"PASS: {len(seen)} operations, {len(groups)} groups, {len(schemas)} models, {examples} explicit examples")
