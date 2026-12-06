#!/usr/bin/env python3
"""Verify a UTF-8, two-column SHA256 manifest rooted at a delivery directory."""
from __future__ import annotations

import hashlib
import sys
from pathlib import Path


def main() -> int:
    if len(sys.argv) != 3:
        print("Usage: python verify_sha256_manifest.py <root-directory> <manifest-file>")
        return 2
    root = Path(sys.argv[1]).resolve()
    manifest = Path(sys.argv[2]).resolve()
    failures: list[str] = []
    checked = 0
    for raw in manifest.read_text(encoding="utf-8-sig").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        parts = line.split(None, 1)
        if len(parts) != 2:
            failures.append(f"Malformed manifest line: {raw}")
            continue
        expected, relative = parts
        candidate = (root / relative.replace("/", str(Path('/')))).resolve()
        if root not in candidate.parents:
            failures.append(f"Path escapes root: {relative}")
            continue
        if not candidate.is_file():
            failures.append(f"Missing: {relative}")
            continue
        actual = hashlib.sha256(candidate.read_bytes()).hexdigest()
        checked += 1
        if actual.lower() != expected.lower():
            failures.append(f"SHA256 mismatch: {relative}: expected {expected}, actual {actual}")
    for item in failures:
        print("FAIL", item)
    if failures:
        print(f"RESULT: FAIL ({checked} files checked, {len(failures)} issue(s))")
        return 1
    print(f"RESULT: PASS ({checked} files checked)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
