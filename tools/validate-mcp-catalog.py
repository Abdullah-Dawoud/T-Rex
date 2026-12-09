#!/usr/bin/env python3
"""Field-level checks over the two committed catalogues: src/Trex.Core/Skills/mcp-catalog.json and skills-catalog.json.

    python3 tools/validate-mcp-catalog.py

Every problem it finds is printed and the exit code is 1. It needs nothing but the two JSON files and McpCatalog.cs, so it runs on a
checkout with no build.

Python, not part of the dotnet build: `dotnet test` never runs this file, so nothing here is covered by the suite unless
something invokes it. Run it by hand from the repository root.
"""
import json,os,re,sys
_HERE=os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _HERE)
import mcp_unproven as unproven_source
T=os.environ.get("TREX_SKILLS_DIR", os.path.join(os.path.dirname(_HERE), "src", "Trex.Core", "Skills"))
if not T.endswith("/"): T+="/"
mcp=json.load(open(T+"mcp-catalog.json")); sk=json.load(open(T+"skills-catalog.json"))
UNPROVEN=unproven_source.production_unproven(T+"McpCatalog.cs")
bad=[]
def err(m): bad.append(m)
REPO=re.compile(r"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"); COMMIT=re.compile(r"^[0-9a-f]{40}$")
SHA=re.compile(r"^[0-9a-f]{64}$"); DATE=re.compile(r"^[0-9]{4}-[0-9]{2}-[0-9]{2}$"); SEC=re.compile(r"^[A-Z][A-Z0-9_]{1,63}$")
PAID=set()
for e in mcp["servers"]:
    m=e["manifest"]; v=e["verify"]; i=e["id"]
    if i!=m["id"]: err(i+" id mismatch")
    if m["kind"]!="mcp" or not m.get("mcp"): err(i+" not mcp")
    if not e["programs"]: err(i+" no program")
    if e["path_argument"] not in ("","folder","file"): err(i+" path arg")
    if m.get("cost") not in ("free","free-tier","paid"): err(i+" cost not stated")
    elif m.get("cost")!="free" and len(m.get("cost_note",""))<20: err(i+" no cost note")
    if len(m.get("guidance",""))<40: err(i+" guidance short")
    mc=m["mcp"]
    if mc["transport"]=="stdio":
        if mc["command"] not in ("npx","uvx"): err(i+" command")
        p=v.get("package") or {}
        if not p.get("name") or not p.get("version"): err(i+" package")
        else:
            pin=f'{p["name"]}@{p["version"]}' if p["kind"]=="npm" else f'{p["name"]}=={p["version"]}'
            if pin not in mc["args"]: err(i+" pin not in args: "+pin+" / "+str(mc["args"]))
        if any(c in a for a in mc["args"] for c in "&|;<>`$\n"): err(i+" shell char")
        if p.get("version")!=m["version"]: err(i+" version mismatch")
    elif mc["transport"]!="http": err(i+" transport")
    if mc["transport"]=="http":
        if not v.get("endpoint"): err(i+" no endpoint")
        elif v["endpoint"]!=mc.get("url",""): err(i+" endpoint differs from url")
        if v.get("package") is not None: err(i+" hosted entry carries a package")
        if v["binding"]!="readme-documents-endpoint": err(i+" hosted binding")
        if not m.get("version"): err(i+" hosted version")
    elif mc["transport"]=="stdio":
        if v.get("endpoint"): err(i+" local entry records an endpoint")
        if v["binding"] not in ("package-metadata","readme-documents-package"): err(i+" local binding")
    if not REPO.match(v["repository"]): err(i+" repo")
    if not COMMIT.match(v["commit"]): err(i+" commit")
    if not v.get("license") or not v["license"].get("path"): err(i+" license path")
    else:
        if not SHA.match(v["license"]["sha256"]): err(i+" license sha")
        if not v["license"]["spdx"]: err(i+" spdx")
        if m["license"].lower()!=v["license"]["spdx"].lower(): err(i+f' license differs: {m["license"]} vs {v["license"]["spdx"]}')
    r=v.get("readme") or {}
    if not r.get("path") or not SHA.match(r.get("sha256","")): err(i+" readme")
    if not DATE.match(v["checked"]): err(i+" checked")
    if v["binding"] not in ("package-metadata","readme-documents-package","readme-documents-endpoint"): err(i+" binding value")
    for n in mc.get("secret_env",[]):
        if not SEC.match(n): err(i+" secret name "+n)
        a=m.get("auth") or {}
        if not (mc.get("secret_notes",{}).get(n)) and not (a.get("type")=="api_key" and a.get("secret")==n and a.get("note")): err(i+" no secret note for "+n)
    a=m.get("auth")
    if a and a.get("type")=="api_key" and a["secret"] not in mc.get("secret_env",[]): err(i+" auth secret")
    if a and "mcp" not in m["permissions"]: err(i+" auth perms")
groups={g["id"] for g in mcp["groups"]}
skill_ids={s["id"] for s in sk["skills"]}
mine={e["id"] for e in mcp["servers"]}
if mine & skill_ids: err("id overlap "+str(mine & skill_ids))
seen={}
for p in mcp["programs"]:
    if not p["servers"]: err("program empty "+p["id"])
    if p["group"] not in groups: err("bad group "+p["id"])
    for sid in p["servers"]:
        if sid!="builtin:autodesk-bridge" and sid not in mine and sid not in skill_ids: err(p["id"]+" names unknown "+sid)
    key=",".join(sorted(p["servers"]))
    if key in seen: err("duplicate program set "+p["id"]+" vs "+seen[key])
    seen[key]=p["id"]
    if not any(s=="builtin:autodesk-bridge" or s in mine or (s in skill_ids) for s in p["servers"]): err("program shows nothing "+p["id"])
for e in mcp["servers"]:
    for pid in e["programs"]:
        if not any(q["id"]==pid and e["id"] in q["servers"] for q in mcp["programs"]): err(e["id"]+" program backlink "+pid)
IDS=re.compile(r"^[a-z0-9][a-z0-9-]{1,62}$")
ids=set()
for s in sk["skills"]:
    i=s["id"]
    if not IDS.match(i): err("skill id "+i)
    if i in ids: err("dup skill "+i)
    ids.add(i)
    if not s.get("name") or len(s["name"])>80: err(i+" name")
    if not s.get("guidance"): err(i+" guidance")
    if s["kind"]=="instructions":
        src=s.get("source")
        if not src: err(i+" no source"); continue
        if not REPO.match(src["repository"]): err(i+" repo")
        if not COMMIT.match(src["commit"]): err(i+" commit")
        if not src["files"] or len(src["files"])+len(src.get("extra_files",[]))>400: err(i+" files count")
        if not any(f["path"]=="SKILL.md" for f in src["files"]): err(i+" no SKILL.md")
        tot=sum(f["size"] for f in src["files"])+sum(f["size"] for f in src.get("extra_files",[]))
        if tot>20*1024*1024: err(i+" too big")
        for f in src["files"]:
            if not SHA.match(f["sha256"]): err(i+" sha "+f["path"])
        tgt=[f["path"] for f in src["files"]]+[f["to"] for f in src.get("extra_files",[])]
        if len({t.lower() for t in tgt})!=len(tgt): err(i+" dup dest")
    if s["kind"]=="mcp":
        mc=s.get("mcp") or {}
        if mc.get("transport")=="http" and not str(mc.get("url","")).startswith("https://"): err(i+" https")
        src=s.get("source")
        if src:
            if not REPO.match(src["repository"]): err(i+" mcp repo")
            if not COMMIT.match(src["commit"]): err(i+" mcp commit")
            if not src["files"]: err(i+" mcp files")
            for f in src["files"]:
                if not SHA.match(f["sha256"]): err(i+" mcp sha "+f["path"])
                if f["size"]<0: err(i+" mcp size")
                if f["path"].startswith("/") or ".." in f["path"].split("/"): err(i+" mcp unsafe "+f["path"])
            tgt=[f["path"] for f in src["files"]]
            if len({t.lower() for t in tgt})!=len(tgt): err(i+" mcp dup")
        proven = bool(src) and len(src["repository"])>0 and len(src["commit"])==40 and len(src["files"])>0
    if s["permissions"] and len(set(s["permissions"]))!=len(s["permissions"]): err(i+" dup perms")
for p in sk["packs"]:
    for sid in p["skills"]:
        if sid not in ids: err("pack "+p["id"]+" unknown "+sid)
# The declared set is read from McpCatalog.cs, so this compares it with the catalogue it governs rather than with a second copy.
def _proven(skill):
    src=skill.get("source") or {}
    return bool(src.get("repository")) and len(src.get("commit") or "")==40 and bool(src.get("files"))
for problem in unproven_source.check(sk["skills"], UNPROVEN, _proven): err(problem)
print("servers",len(mcp["servers"]),"programs",len(mcp["programs"]),"skills",len(sk["skills"]))
print("unproven read from", T+"McpCatalog.cs", "->", ", ".join(sorted(UNPROVEN)))
print("PROBLEMS:",len(bad))
for b in bad: print(" -",b)
sys.exit(1 if bad else 0)
