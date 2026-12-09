#!/usr/bin/env python3
"""Run every catalogue checker and say pass or fail in one line.

    python3 tools/check-catalogues.py [-v]

Three checkers, in this order:
  validate-mcp-catalog.py   field-level checks over the two committed JSON files
  audit-mcp-catalog.py      the McpCatalogTests assertions that are a pure function of those files
  verify-mcp-catalog.py     re-reads each entry's licence and README at its pinned commit, and asks npm and PyPI

One line per checker as it finishes, then the answer: `catalogues: PASS` or `catalogues: FAIL (n of 3)`. A checker that fails has its own
output printed under it, because the reason is what you want first. -v is passed to the checkers that take it.

verify-mcp-catalog.py needs the network, since it fetches from GitHub, npm and PyPI. The other two work on a checkout with no network.

Python, not part of the dotnet build: `dotnet test` never runs this file, so nothing here is covered by the suite unless
something invokes it. Run it by hand from the repository root.
"""
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
CHECKERS = [
    ("validate", "validate-mcp-catalog.py", False),
    ("audit", "audit-mcp-catalog.py", False),
    ("verify", "verify-mcp-catalog.py", True),
]


def main():
    verbose = "-v" in sys.argv
    results = []
    for label, filename, takes_verbose in CHECKERS:
        command = [sys.executable, os.path.join(HERE, filename)]
        if verbose and takes_verbose:
            command.append("-v")
        finished = subprocess.run(command, capture_output=True, text=True)
        output = (finished.stdout + finished.stderr).strip()
        passed = finished.returncode == 0
        results.append((label, filename, passed, output))
        print(f"{'pass' if passed else 'FAIL'}  {label:9} {filename}")
        if not passed:
            for line in output.splitlines():
                print("        " + line)

    failed = [r for r in results if not r[2]]
    print()
    if failed:
        print(f"catalogues: FAIL ({len(failed)} of {len(results)}): " + ", ".join(r[0] for r in failed))
        return 1
    print(f"catalogues: PASS ({len(results)} of {len(results)})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
