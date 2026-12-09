#!/usr/bin/env python3
"""Re-checks every entry in src/Trex.Core/Skills/mcp-catalog.json against its own evidence.

    python3 tools/verify-mcp-catalog.py [-v]

For each server it reads the licence file and the README at the pinned commit and compares the SHA-256 recorded in the catalog. A local entry
must also start the exact npm or PyPI version recorded for it; a hosted entry must record the endpoint it connects to. Exit code 1 means at
least one entry no longer matches what the catalog says about it; the fix is a review, not a silent re-hash.
"""
import hashlib
import json
import pathlib
import sys
import urllib.parse
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parent.parent
CATALOG = ROOT / "src" / "Trex.Core" / "Skills" / "mcp-catalog.json"
HEADERS = {"User-Agent": "trex-mcp-catalog-verifier/1.0"}


def fetch(url, timeout=30):
    request = urllib.request.Request(url, headers=HEADERS)
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return response.read()


def package_version(kind, name):
    if kind == "npm":
        data = json.loads(fetch("https://registry.npmjs.org/" + urllib.parse.quote(name, safe="")))
        return data.get("dist-tags", {}).get("latest", "")
    data = json.loads(fetch(f"https://pypi.org/pypi/{name}/json"))
    return data["info"]["version"]


def check(entry, verbose):
    problems = []
    verify = entry.get("verify") or {}
    manifest = entry.get("manifest") or {}
    repository = verify.get("repository", "")
    commit = verify.get("commit", "")
    if not repository or not commit:
        return [f"{entry.get('id')}: no repository or commit recorded"]
    for key in ("license", "readme"):
        record = verify.get(key) or {}
        path = record.get("path", "")
        expected = record.get("sha256", "")
        if not path or not expected:
            problems.append(f"{entry['id']}: {key} file not recorded")
            continue
        try:
            body = fetch(f"https://raw.githubusercontent.com/{repository}/{commit}/{path}")
        except Exception as error:  # network or 404
            problems.append(f"{entry['id']}: {key} {path} could not be read at {commit[:7]} ({error})")
            continue
        actual = hashlib.sha256(body).hexdigest()
        if actual != expected:
            problems.append(f"{entry['id']}: {key} {path} changed ({expected[:12]} -> {actual[:12]})")
        elif verbose:
            print(f"  ok  {entry['id']}: {key} {path} {actual[:12]}")
    if (manifest.get("mcp") or {}).get("transport") == "http":
        # A hosted entry starts no package: what it proves is the endpoint, and that the recorded one is the one it connects to.
        endpoint = verify.get("endpoint", "")
        if not endpoint:
            problems.append(f"{entry['id']}: no endpoint recorded")
        elif endpoint != (manifest.get("mcp") or {}).get("url", ""):
            problems.append(f"{entry['id']}: the recorded endpoint is not the one the entry connects to")
        return problems
    package = verify.get("package") or {}
    kind, name, version = package.get("kind", ""), package.get("name", ""), package.get("version", "")
    if kind not in ("npm", "pypi") or not name or not version:
        problems.append(f"{entry['id']}: package not recorded")
        return problems
    try:
        latest = package_version(kind, name)
    except Exception as error:
        problems.append(f"{entry['id']}: {kind} package {name} could not be read ({error})")
        return problems
    if latest != version:
        problems.append(f"{entry['id']}: {kind} {name} is at {latest}, the catalog pins {version}")
    args = (manifest.get("mcp") or {}).get("args") or []
    pinned = f"{name}@{version}" if kind == "npm" else f"{name}=={version}"
    if pinned not in args:
        problems.append(f"{entry['id']}: the command line does not start {pinned}")
    if manifest.get("version") != version:
        problems.append(f"{entry['id']}: the manifest version is {manifest.get('version')}, the package is {version}")
    return problems


def main():
    verbose = "-v" in sys.argv
    catalog = json.loads(CATALOG.read_text(encoding="utf-8"))
    servers = catalog.get("servers", [])
    failures = []
    for entry in servers:
        found = check(entry, verbose)
        failures.extend(found)
        print(f"{'FAIL' if found else 'ok  '} {entry.get('id', '?'):30} {entry.get('verify', {}).get('repository', '')}")
    print()
    print(f"{len(servers)} entries checked, {len(failures)} problem(s)")
    for line in failures:
        print("  " + line)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
