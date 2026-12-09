"""The unproven list, read out of the production code instead of copied into each script.

McpCatalog.Unproven in src/Trex.Core/Skills/McpCatalog.cs is the only authoritative copy: the app builds the Catalog tab from it and
McpCatalogTests reads it directly. A script that carries its own copy can drift from it silently, and that is exactly how a green Python
run sat beside a red C# run. There is nothing to drift when the set is read from its source, so this module reads it and refuses to
return an empty set: an empty set would quietly pass every entry.

check() compares the parsed set against the catalogues it governs, in both directions, so a rot in the parse (a rename, a moved file,
a set that no longer matches) fails loudly instead of passing everything.

Python, not part of the dotnet build: `dotnet test` never runs this file, so nothing here is covered by the suite unless
something invokes it. Run it by hand from the repository root.
"""
import io
import re

DECLARATION = re.compile(
    r"Unproven\s*\{\s*get;\s*\}\s*=\s*new\s+HashSet<string>\(StringComparer\.Ordinal\)\s*\{(?P<body>.*?)\};",
    re.S)
ID = re.compile(r'"([a-z0-9][a-z0-9-]*)"')


def production_unproven(path):
    """The ids named unproven in McpCatalog.cs, or a loud failure. Never an empty set."""
    try:
        text = io.open(path, encoding="utf-8").read()
    except OSError as error:
        raise SystemExit("cannot read " + path + ": " + str(error) + " (the unproven list is read from the production code, not copied)")
    found = DECLARATION.search(text)
    if found is None:
        raise SystemExit("no Unproven set found in " + path + " (has it been renamed or moved?)")
    body = "\n".join(line.split("//")[0] for line in found.group("body").splitlines())
    ids = ID.findall(body)
    if not ids:
        raise SystemExit("the Unproven set in " + path + " parsed as empty")
    return set(ids)


def check(skills, unproven, proven):
    """Every disagreement between the declared set and the catalogue, as a list of sentences. Empty means they agree."""
    problems = []
    mcp = [skill for skill in skills if skill.get("kind") == "mcp"]
    ids = {skill["id"] for skill in mcp}
    for skill in mcp:
        if not proven(skill) and skill["id"] not in unproven:
            problems.append(skill["id"] + " records nothing to check and is not named unproven")
        if proven(skill) and skill["id"] in unproven:
            problems.append(skill["id"] + " is proven and also named unproven")
    for named in sorted(unproven):
        if named not in ids:
            problems.append(named + " is named unproven but is not an MCP entry in the skill catalog")
    return problems
