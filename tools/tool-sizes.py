"""Writes src/Trex.Core/Integrations/tool-sizes.json: what each tool T-Rex offers downloads, read from where it is downloaded.

T-Rex shows the size before it offers or installs anything. The versions it installs are pinned, so a size read once stays right until the pin
changes; run this again then:  python tools/tool-sizes.py  (needs uv and npm; it reads package lists and file sizes and downloads no package).

Python packages are counted as the wheels a 64-bit Windows computer with Python 3.12 gets, npm packages as what they unpack to,
programs as their installer. A tool whose size can't be read keeps the size it had.
"""
from __future__ import annotations

import concurrent.futures as futures
import datetime
import json
import pathlib
import re
import subprocess
import sys
import tempfile
import threading
import urllib.error
import urllib.parse
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parent.parent
CORE = ROOT / "src" / "Trex.Core"
OUT = CORE / "Integrations" / "tool-sizes.json"
TODAY = datetime.date.today().isoformat()
_seen: dict[str, object] = {}
_gate = threading.Lock()


def fetch(url: str, head: bool = False, raw: bool = False):
    key = ("H " if head else "G ") + url
    with _gate:
        if key in _seen:
            return _seen[key]
    request = urllib.request.Request(url, method="HEAD" if head else "GET", headers={"User-Agent": "T-Rex tool sizes"})
    with urllib.request.urlopen(request, timeout=30) as answer:
        value = int(answer.headers.get("Content-Length") or 0) if head else answer.read()
    if not head and not raw:
        value = json.loads(value)
    with _gate:
        _seen[key] = value
    return value


def wheel(name: str, version: str) -> int:
    """The size of the file pip takes on 64-bit Windows with Python 3.12."""
    files = fetch(f"https://pypi.org/pypi/{name}/{version}/json")["urls"]

    def rank(file: dict) -> int:
        tail = file["filename"].lower()
        if not tail.endswith(".whl"):
            return 5
        if "win_amd64" in tail:
            return 0 if "cp312" in tail else 1 if "abi3" in tail or "py3" in tail else 3
        return 2 if tail.endswith("-any.whl") else 9
    best = min(files, key=rank, default=None)
    if best is None or rank(best) == 9:
        raise LookupError(f"no file of {name} {version} fits Windows")
    return best["size"]


def pip(requirements: str) -> dict:
    total = 0
    for line in requirements.replace("\\\n", " ").splitlines():
        found = re.match(r"^([A-Za-z0-9._-]+)(?:\[[^\]]*\])?==([^ ;]+)\s*(?:;\s*([^\\#]+?))?\s*(?:--hash|#|$)", line.strip())
        if not found:
            continue
        name, version, marker = found.groups()
        if marker and not applies(marker):
            continue
        total += wheel(name, version)
    if not total:
        raise LookupError("nothing to install")
    return {"download": total}


def applies(marker: str) -> bool:
    from pip._vendor.packaging.markers import Marker
    return Marker(marker.strip()).evaluate({
        "python_version": "3.12", "python_full_version": "3.12.10", "sys_platform": "win32", "platform_system": "Windows", "os_name": "nt",
        "platform_machine": "AMD64", "implementation_name": "cpython", "platform_python_implementation": "CPython", "extra": ""})


def uvx(package: str) -> dict:
    # Most fit Python 3.12; a few servers ask for a newer one, or for a package that only has a preview version.
    for more in (["--python-version", "3.12"], ["--python-version", "3.14"], ["--python-version", "3.12", "--prerelease", "allow"]):
        answer = subprocess.run(["uv", "pip", "compile", "-", *more, "--python-platform", "windows", "--no-header", "--no-annotate", "-q"],
                                input=package, capture_output=True, text=True, timeout=120)
        if not answer.returncode:
            return pip(answer.stdout)
    raise LookupError(answer.stderr.strip()[-200:])


def npm_lock(lock: dict) -> dict:
    def one(item: tuple[str, dict]) -> int:
        path, package = item
        if not path or package.get("link") or not package.get("resolved"):
            return 0
        if package.get("os") and not ("win32" in package["os"] or all(x.startswith("!") for x in package["os"]) and "!win32" not in package["os"]):
            return 0
        if package.get("cpu") and "x64" not in package["cpu"]:
            return 0
        name = package.get("name") or path.rsplit("node_modules/", 1)[-1]
        about = fetch(f"https://registry.npmjs.org/{name.replace('/', '%2f')}/{urllib.parse.quote(package['version'])}")
        return about["dist"].get("unpackedSize") or 0  # the registry says what a package unpacks to, not what its file weighs
    with futures.ThreadPoolExecutor(12) as pool:
        return {"disk": sum(pool.map(one, lock["packages"].items()))}


def npx(package: str) -> dict:
    name, version = package.rsplit("@", 1)
    with tempfile.TemporaryDirectory() as folder:
        (pathlib.Path(folder) / "package.json").write_text(json.dumps({"name": "size", "private": True, "dependencies": {name: version}}))
        done = subprocess.run("npm install --package-lock-only --ignore-scripts --no-audit --no-fund", cwd=folder, shell=True, capture_output=True, text=True, timeout=180)
        if done.returncode:
            raise LookupError(done.stderr.strip()[-200:])
        return npm_lock(json.loads((pathlib.Path(folder) / "package-lock.json").read_text()))


def winget(package: str, version: str) -> dict:
    base = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/"
    text = fetch(f"{base}{package[0].lower()}/{package.replace('.', '/')}/{version}/{package}.installer.yaml", raw=True).decode("utf-8", "replace")
    parts = re.split(r"\n- (?=Architecture|InstallerLocale)", text)
    chosen = next((p for p in parts[1:] if re.search(r"Architecture: x64", p)), text)
    # curl uses the system's certificates, which reach the download servers of every publisher; Python's own list misses some.
    answer = subprocess.run(["curl", "-sfIL", "--max-time", "40", re.search(r"InstallerUrl: (\S+)", chosen)[1]], capture_output=True, text=True, timeout=60)
    lengths = [int(size) for size in re.findall(r"(?im)^content-length: (\d+)", answer.stdout)]
    if answer.returncode or not lengths:
        raise LookupError("the installer's address gave no size")
    return {"download": lengths[-1]}


def release(repository: str, pattern: str) -> dict:
    answer = subprocess.run(["gh", "api", f"repos/{repository}/releases?per_page=15"], capture_output=True, text=True, encoding="utf-8", timeout=60)
    for item in json.loads(answer.stdout):
        sizes = [asset["size"] for asset in item["assets"] if re.search(pattern, asset["name"], re.I)]
        if sizes and not item["draft"]:
            return {"download": min(sizes)}
    raise LookupError("no file for Windows in the latest releases")


# Programs whose own page installs them: the file a person with Windows downloads.
RELEASES = {
    "voicestudio": ("debpalash/VoiceStudio", r"(x64|win|setup).*\.(exe|msi)$"), "appflowy": ("AppFlowy-IO/AppFlowy", r"windows.*\.(exe|msi|zip)$"),
    "openwhispr": ("OpenWhispr/openwhispr", r"\.(exe|msi)$"), "cap": ("CapSoftware/Cap", r"\.(exe|msi)$"),
    "comfyui": ("Comfy-Org/ComfyUI", r"portable.*nvidia\.7z$|portable_nvidia\.7z$"), "goose": ("aaif-goose/goose", r"^goose-x86_64-pc-windows-msvc\.zip$"),
    "mistral-rs": ("EricLBuehler/mistral.rs", r"windows.*\.(zip|exe)$"),
}


def entries() -> dict[str, dict]:
    """The fields of the C# catalog this needs, per entry."""
    text = (CORE / "Integrations" / "IntegrationCatalog.cs").read_text(encoding="utf-8-sig")
    found = {}
    for block in re.split(r"\n        new\(\)\n        \{", text)[1:]:
        field = lambda name: (re.search(rf'\b{name} = (?:IntegrationPins\.Text\()?"([^"]+)"', block) or [None, ""])[1]
        found[field("Id")] = {name: field(name) for name in ("PipRequirements", "NpmLock", "WingetId", "WingetVersion", "SkillRef", "Repository")} \
            | {"folders": re.findall(r'"([^"]+)"', (re.search(r"SkillFolders = \[([^\]]*)\]", block) or [None, ""])[1])}
    return found


def folder_size(repository: str, commit: str, folders: list[str]) -> dict:
    answer = subprocess.run(["gh", "api", f"repos/{repository}/git/trees/{commit}?recursive=1"], capture_output=True, text=True, encoding="utf-8", timeout=60)
    tree = json.loads(answer.stdout)["tree"]
    total = sum(item.get("size", 0) for item in tree if any(item["path"].startswith(folder.rstrip("/") + "/") for folder in folders))
    return {"download": total, "disk": total}


def repository(name: str) -> dict:
    """What a project that installs from its own repository downloads at least: the repository itself."""
    answer = subprocess.run(["gh", "api", f"repos/{name}"], capture_output=True, text=True, encoding="utf-8", timeout=60)
    return {"download": json.loads(answer.stdout)["size"] * 1024}


def version(path: str) -> str:
    return re.search(r'const string Version = "([^"]+)"', (CORE / path).read_text(encoding="utf-8-sig"))[1]


def jobs() -> dict[str, callable]:
    pins, work = CORE / "Integrations" / "Pins", {}
    for name, e in entries().items():
        if e["PipRequirements"]:
            work[name] = lambda e=e: pip((pins / e["PipRequirements"]).read_text(encoding="utf-8"))
        elif e["NpmLock"]:
            work[name] = lambda e=e: npm_lock(json.loads((pins / e["NpmLock"]).read_text(encoding="utf-8")))
        elif e["WingetId"]:
            work[name] = lambda e=e: winget(e["WingetId"], e["WingetVersion"])
        elif e["folders"] and e["SkillRef"]:
            work[name] = lambda e=e: folder_size(e["Repository"], e["SkillRef"], e["folders"])
        elif name in RELEASES:
            work[name] = lambda name=name: release(*RELEASES[name])
        elif e["Repository"]:
            work[name] = lambda e=e: repository(e["Repository"])
    work["extension:graphify"] = lambda: uvx("graphifyy[mcp]==" + version("Connections/GraphifyExtension.cs"))
    work["extension:cisco-skill-scanner"] = lambda: uvx("cisco-ai-skill-scanner==" + version("Skills/SkillSecurityScanner.cs"))
    servers = [entry["manifest"] for entry in json.loads((CORE / "Skills" / "mcp-catalog.json").read_text(encoding="utf-8"))["servers"]]
    servers += [skill for skill in json.loads((CORE / "Skills" / "skills-catalog.json").read_text(encoding="utf-8"))["skills"] if skill.get("mcp")]
    for manifest in servers:
        words = " ".join(manifest["mcp"].get("args") or [])
        command = manifest["mcp"].get("command", "")
        if command == "uvx" and (found := re.search(r"[A-Za-z0-9._-]+(?:\[[^\]]*\])?==[^ ]+", words)):
            work["mcp:" + manifest["id"]] = lambda package=found[0]: uvx(package)
        elif command == "npx" and (found := re.search(r"(?:@[\w.-]+/)?[\w.-]+@\d[^ ]*", words)):
            work["mcp:" + manifest["id"]] = lambda package=found[0]: npx(package)
    return work


def save(sizes: dict) -> None:
    """One tool on one line, after each one, so a run that is stopped keeps what it read."""
    lines = [f' {json.dumps(name)}: {json.dumps(size)}' for name, size in sorted(sizes.items())]
    OUT.write_text("{\n" + ",\n".join(lines) + "\n}\n", encoding="utf-8", newline="\n")


def main() -> int:
    sizes = json.loads(OUT.read_text(encoding="utf-8")) if OUT.exists() else {}
    work = jobs()
    if only := sys.argv[1:]:
        work = {name: job for name, job in work.items() if name in only}
    else:
        sizes = {name: value for name, value in sizes.items() if name in work}
    failed = 0
    with futures.ThreadPoolExecutor(8) as pool:
        running = {pool.submit(job): name for name, job in work.items()}
        for done in futures.as_completed(running):
            name = running[done]
            try:
                size = {key: value for key, value in done.result().items() if value}
                if not size:
                    raise LookupError("no size given")
                sizes[name] = {**size, "checked": TODAY}
                save(sizes)
            except (LookupError, OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError, urllib.error.URLError) as problem:
                failed += 1
                print(f"{name}: {type(problem).__name__}: {str(problem)[:200]}", file=sys.stderr)
    save(sizes)
    print(f"{len(sizes)} sizes, {failed} not read")
    return 0


if __name__ == "__main__":
    sys.exit(main())
