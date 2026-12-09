#!/usr/bin/env python3
"""Reproduce, from the two committed JSON files, every assertion in McpCatalogTests that is a pure function of those files.

    python3 tools/audit-mcp-catalog.py

Anything that needs the C# runtime (the serializer, the page, the wizard) cannot be reproduced here and is listed as not reproducible.

Python, not part of the dotnet build: `dotnet test` never runs this file, so nothing here is covered by the suite unless
something invokes it. Run it by hand from the repository root.
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mcp_unproven as unproven_source

T = os.environ.get("TREX_SKILLS_DIR", os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "src", "Trex.Core", "Skills"))
if not T.endswith("/"):
    T += "/"
cat = json.load(open(T + "mcp-catalog.json"))
skl = json.load(open(T + "skills-catalog.json"))

SERVERS = cat["servers"]
PROGRAMS = cat["programs"]
GROUPS = {g["id"] for g in cat["groups"]}
SKILLS = skl["skills"]
BRIDGE = "builtin:autodesk-bridge"
UNPROVEN = unproven_source.production_unproven(T + "McpCatalog.cs")
SHA = re.compile(r"^[0-9a-f]{64}$")
COMMIT = re.compile(r"^[0-9a-f]{40}$")

results = []


def test(name):
    def wrap(fn):
        try:
            fn()
            results.append((name, "PASS", ""))
        except AssertionError as error:
            results.append((name, "FAIL", str(error)))
        return fn
    return wrap


def proven(skill):
    source = skill.get("source") or {}
    return bool(source.get("repository")) and len(source.get("commit") or "") == 40 and bool(source.get("files"))


def available():
    ids = {BRIDGE} | {entry["id"] for entry in SERVERS}
    ids |= {skill["id"] for skill in SKILLS if skill.get("kind") == "mcp" and proven(skill)}
    return ids


AVAILABLE = available()


def problems(entry):
    """Mirror of McpCatalog.Problems."""
    found = []
    m, v = entry["manifest"], entry["verify"]
    if entry["id"] != m["id"]:
        found.append("id mismatch")
    if m.get("kind") != "mcp" or not m.get("mcp"):
        return found + ["not mcp"]
    if len(m.get("guidance") or "") < 40:
        found.append("guidance")
    if not entry["programs"]:
        found.append("program")
    if entry.get("path_argument", "") not in ("", "folder", "file"):
        found.append("path argument")
    if m.get("cost") not in ("free", "free-tier", "paid"):
        found.append("cost not stated")
    elif m.get("cost") != "free" and len(m.get("cost_note") or "") < 20:
        found.append("no cost note")
    mc = m["mcp"]
    if mc["transport"] == "stdio":
        if mc["command"] not in ("npx", "uvx"):
            found.append("command")
        p = v.get("package") or {}
        if not p.get("name") or not p.get("version"):
            found.append("package")
        else:
            pin = f'{p["name"]}@{p["version"]}' if p["kind"] == "npm" else f'{p["name"]}=={p["version"]}'
            if pin not in mc["args"]:
                found.append("pin")
        if any(c in a for a in mc["args"] for c in "&|;<>`$\n"):
            found.append("shell char")
    elif mc["transport"] == "http":
        if not v.get("endpoint"):
            found.append("endpoint")
        elif v["endpoint"] != mc.get("url"):
            found.append("endpoint mismatch")
        if v.get("package") is not None:
            found.append("hosted with package")
        if v.get("binding") != "readme-documents-endpoint":
            found.append("binding")
    else:
        found.append("transport")
    if not re.match(r"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", v.get("repository") or ""):
        found.append("repository")
    if not COMMIT.match(v.get("commit") or ""):
        found.append("commit")
    lic = v.get("license") or {}
    if not lic.get("path"):
        found.append("licence path")
    else:
        if not SHA.match(lic.get("sha256") or ""):
            found.append("licence sha")
        if not lic.get("spdx"):
            found.append("spdx")
        if m.get("license") and m["license"].lower() != lic["spdx"].lower():
            found.append("licence differs")
    rd = v.get("readme") or {}
    if not rd.get("path") or not SHA.match(rd.get("sha256") or ""):
        found.append("readme")
    if not re.match(r"^[0-9]{4}-[0-9]{2}-[0-9]{2}$", v.get("checked") or ""):
        found.append("checked")
    if v.get("binding") not in ("package-metadata", "readme-documents-package", "readme-documents-endpoint"):
        found.append("binding")
    if any(not re.match(r"^[A-Z][A-Z0-9_]{1,63}$", name) for name in mc.get("secret_env") or []):
        found.append("setting name")
    auth = m.get("auth")
    if auth and auth.get("type") == "api_key" and auth.get("secret") not in (mc.get("secret_env") or []):
        found.append("key not a setting")
    if auth and "mcp" not in (m.get("permissions") or []):
        found.append("no mcp permission")
    return found


@test("Every_entry_passes_its_own_evidence_check")
def _():
    assert SERVERS, "no servers"
    for entry in SERVERS:
        found = problems(entry)
        assert not found, f'{entry["id"]}: {found}'


@test("Every_entry_says_what_it_is_and_when_it_fits")
def _():
    for entry in SERVERS:
        assert len(entry["manifest"].get("guidance") or "") >= 40, entry["id"] + " guidance"
    for skill in SKILLS:
        assert (skill.get("guidance") or "").strip(), skill["id"] + " guidance"


@test("An_entry_that_loses_its_evidence_is_dropped_at_load")
def _():
    first = SERVERS[0]
    broken = {"id": first["id"], "programs": first["programs"], "manifest": first["manifest"], "verify": {}}
    assert problems(broken), "a stripped entry passed Problems"


@test("Every_entry_carries_one_complete_evidence_set_of_its_two_shapes")
def _():
    for entry in SERVERS:
        v, m = entry["verify"], entry["manifest"]
        assert COMMIT.match(v["commit"]), entry["id"] + " commit"
        assert SHA.match(v["license"]["sha256"]), entry["id"] + " licence sha"
        assert SHA.match(v["readme"]["sha256"]), entry["id"] + " readme sha"
        assert v["license"]["spdx"], entry["id"] + " spdx"
        assert v["license"]["spdx"] == m["license"], entry["id"] + " licence mismatch"
        assert m["version"], entry["id"] + " version"
        if m["mcp"]["transport"] == "stdio":
            assert v["package"], entry["id"] + " no package"
            assert v["package"]["version"] == m["version"], entry["id"] + " package version differs from manifest version"
            assert v["binding"] in ("package-metadata", "readme-documents-package"), entry["id"] + " binding"
            assert not v.get("endpoint"), entry["id"] + " local entry records an endpoint"
        else:
            assert v["package"] is None, entry["id"] + " hosted entry records a package"
            assert v.get("endpoint"), entry["id"] + " no endpoint"
            assert v["endpoint"] == m["mcp"].get("url"), entry["id"] + " endpoint mismatch"
            assert v["binding"] == "readme-documents-endpoint", entry["id"] + " binding"
    assert any(e["manifest"]["mcp"]["transport"] == "http" for e in SERVERS), "no hosted entry"
    assert any(e["manifest"]["mcp"]["transport"] == "stdio" for e in SERVERS), "no local entry"


@test("Every_local_entry_starts_a_pinned_package_and_never_a_shell")
def _():
    for entry in SERVERS:
        mc = entry["manifest"]["mcp"]
        if mc["transport"] != "stdio":
            continue
        assert mc["command"] in ("npx", "uvx"), entry["id"] + " command"
        p = entry["verify"]["package"]
        pin = f'{p["name"]}@{p["version"]}' if p["kind"] == "npm" else f'{p["name"]}=={p["version"]}'
        assert pin in mc["args"], entry["id"] + " pin " + pin
        assert not any(c in a for a in mc["args"] for c in "&|;<>`$\n"), entry["id"] + " shell char"


@test("Every_program_points_at_a_server_one_of_the_two_catalogs_carries")
def _():
    mine = {entry["id"] for entry in SERVERS}
    skill_ids = {s["id"] for s in SKILLS if s.get("kind") == "mcp"}
    for program in PROGRAMS:
        assert program["servers"], program["id"] + " no servers"
        assert program["group"] in GROUPS, program["id"] + " group"
        for sid in program["servers"]:
            assert sid == BRIDGE or sid in mine or sid in skill_ids, f'{program["id"]} lists {sid}'
        assert any(sid in AVAILABLE for sid in program["servers"]), program["id"] + " shows nothing"
    for entry in SERVERS:
        assert entry["programs"], entry["id"] + " no program"
        for pid in entry["programs"]:
            assert any(p["id"] == pid and entry["id"] in p["servers"] for p in PROGRAMS), f'{entry["id"]} points at {pid}'


@test("Every_server_the_tab_offers_says_whether_it_is_free_or_paid_and_what_the_paid_part_is")
def _():
    offered = [e["manifest"] for e in SERVERS] + [s for s in SKILLS if s.get("kind") == "mcp"]
    offered = [m for m in offered if m["id"] in AVAILABLE]
    assert offered, "nothing offered"
    for m in offered:
        assert m.get("cost") in ("free", "free-tier", "paid"), m["id"] + " cost"
        if m["cost"] != "free":
            assert len(m.get("cost_note") or "") > 20, m["id"] + " cost note"
    by_id = {s["id"]: s for s in SKILLS}
    for sid in ["brave-search", "tavily-search", "firecrawl", "exa-search", "figma-context", "supabase-mcp", "sentry-mcp"]:
        assert sid in AVAILABLE, sid + " not offered"
        assert (by_id[sid].get("cost_note") or "").strip(), sid + " cost note"
    assert "linear-mcp" not in AVAILABLE, "linear-mcp offered"


@test("No_two_programs_hold_the_same_set_of_servers")
def _():
    seen = {}
    for program in PROGRAMS:
        key = ",".join(sorted(program["servers"]))
        assert key not in seen, f'{program["id"]} same servers as {seen.get(key)}'
        seen[key] = program["id"]


@test("A_server_both_catalogs_carry_appears_once")
def _():
    mine = {entry["id"] for entry in SERVERS}
    skill_ids = {s["id"] for s in SKILLS if s.get("kind") == "mcp"}
    assert len(AVAILABLE) == len(set(AVAILABLE)), "duplicate ids in the available set"
    assert not (mine & skill_ids), f"both catalogs carry {mine & skill_ids}"
    for program in PROGRAMS:
        assert len(program["servers"]) == len(set(program["servers"])), program["id"] + " repeats a server"


@test("Every_entry_states_its_cost_and_any_key_it_needs_is_one_of_its_settings")
def _():
    for entry in SERVERS:
        m = entry["manifest"]
        assert m.get("cost") in ("free", "free-tier", "paid"), entry["id"] + " cost"
        auth = m.get("auth")
        if auth and auth.get("type") == "api_key":
            assert auth["secret"] in (m["mcp"].get("secret_env") or []), entry["id"] + " key not a setting"


@test("The_unproven_list_is_read_from_the_production_set_and_agrees_with_the_catalogue")
def _():
    problems = unproven_source.check(SKILLS, UNPROVEN, proven)
    assert not problems, "; ".join(problems)


@test("Every_mcp_entry_in_the_skill_catalog_is_proven_or_named_as_unproven")
def _():
    for skill in SKILLS:
        if skill.get("kind") != "mcp":
            continue
        assert proven(skill) or skill["id"] in UNPROVEN, skill["id"] + " records nothing to check"


@test("A_page_opened_for_a_value_is_named_in_the_sentence_that_opens_it")
def _():
    for entry in SERVERS:
        auth = entry["manifest"].get("auth")
        if auth and (auth.get("setup_url") or ""):
            assert (auth.get("note") or "").strip(), entry["id"] + " opens a page with nothing said about it"


@test("The_catalog_covers_the_programs_people_asked_for_by_name")
def _():
    for pid in ["revit", "autocad", "blender", "freecad", "fusion360", "solidworks", "inkscape", "qgis", "google-workspace",
                "github", "gitlab", "notion", "jira-confluence", "obsidian", "postgres", "sqlite", "files", "search", "pdf",
                "word", "excel", "browser", "code-docs", "windows", "repomix", "youtube"]:
        assert any(p["id"] == pid and p["servers"] for p in PROGRAMS), pid + " missing"
    assert len(SERVERS) >= 30, f"only {len(SERVERS)} servers"


@test("Every_server_that_asks_for_a_value_says_where_that_value_comes_from")
def _():
    for entry in SERVERS:
        m = entry["manifest"]
        mc = m["mcp"]
        if not mc.get("secret_env"):
            continue
        auth = m.get("auth")
        notes = mc.get("secret_notes") or {}
        for name in mc["secret_env"]:
            covered = bool((notes.get(name) or "").strip()) or (
                auth and auth.get("type") == "api_key" and auth.get("secret") == name and (auth.get("note") or "").strip())
            assert covered, f'{entry["id"]} asks for {name} without saying where it comes from'


@test("The_tab_offers_no_server_the_entry_cannot_prove")
def _():
    for skill in SKILLS:
        if skill.get("kind") != "mcp":
            continue
        offered = skill["id"] in AVAILABLE
        assert offered == (proven(skill) and skill["id"] not in UNPROVEN), skill["id"] + " offered without proof"


for name, status, detail in results:
    print(f"{status:4} {name}" + (f"  -> {detail}" if detail else ""))
print()
print("checked:", len(results), "| failed:", sum(1 for r in results if r[1] == "FAIL"))
sys.exit(1 if any(r[1] == "FAIL" for r in results) else 0)
