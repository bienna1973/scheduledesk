#!/usr/bin/env python3
"""Check frozen Golden evidence references without rewriting source files."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

CASES = {
    "GD-001": "frozen-1.0.1",
    "GD-044-v1": "frozen-1.0.1",
    "GD-016b": "frozen-1.1.0",
    "GD-026-2": "frozen-1.1.0",
}
HASH_FOR_PATH = {
    "artifactPath": "artifactSha256",
    "recomputationScriptPath": "recomputationScriptSha256",
    "mathReviewReport": "mathReviewReportSha256",
    "inputFixturePath": "inputFileSha256",
    "reportPath": "reportSha256",
}
PATH_KEYS = {
    "artifactPath", "recomputationScriptPath", "mathReviewReport",
    "independentReviewerProgram", "inputFixturePath", "reportPath",
    "recordPath", "sourceCandidateExpected", "sourceFormalExpected1_0_0",
    "path",
}


def fail(message: str) -> None:
    raise ValueError(message)


def resolve_ref(root: Path, base: Path, value: str) -> Path:
    value = value.split("#", 1)[0]
    if value.startswith("docs/"):
        result = (root / value).resolve()
    else:
        result = (base / value).resolve()
    if not result.is_relative_to(root) or not result.is_file():
        fail(f"missing or outside-root evidence reference: {value}")
    return result


def visit(root: Path, base: Path, value: object, where: str) -> int:
    checked = 0
    if isinstance(value, dict):
        for key, item in value.items():
            if key in PATH_KEYS and isinstance(item, str):
                target = resolve_ref(root, base, item)
                hash_key = HASH_FOR_PATH.get(key)
                if hash_key and isinstance(value.get(hash_key), str):
                    actual = hashlib.sha256(target.read_bytes()).hexdigest()
                    expected = value[hash_key].removeprefix("sha256:")
                    if actual.lower() != expected.lower():
                        fail(f"evidence SHA mismatch at {where}.{key}: {item}; expected={expected}, actual={actual}")
                    print(f"PATH_SHA PASS {where}.{key} sha256:{actual}")
                else:
                    print(f"PATH PASS {where}.{key} {item}")
                checked += 1
            if isinstance(item, (dict, list)):
                checked += visit(root, base, item, f"{where}.{key}")
    elif isinstance(value, list):
        for index, item in enumerate(value):
            checked += visit(root, base, item, f"{where}[{index}]")
    return checked


def check(root: Path) -> None:
    root = root.resolve()
    total = 0
    for case, version in CASES.items():
        folder = root / "docs" / "golden-fixtures" / version / case
        manifest = json.loads((folder / "manifest.json").read_text(encoding="utf-8-sig"))
        expected = json.loads((folder / "expected.json").read_text(encoding="utf-8-sig"))
        if version == "frozen-1.1.0":
            for name_key, hash_key in (("fixturePath", "fixtureSha256"), ("expectedPath", "expectedSha256")):
                path = resolve_ref(root, folder, manifest[name_key])
                actual = hashlib.sha256(path.read_bytes()).hexdigest()
                if actual.lower() != manifest[hash_key].lower():
                    fail(f"{case} {name_key} SHA mismatch: expected={manifest[hash_key]} actual={actual}")
                print(f"MANIFEST_SHA PASS {case}/{manifest[name_key]} sha256:{actual}")
                total += 1
        else:
            for name in ("fixture.json", "expected.json", "manifest.json"):
                target = folder / name
                if not target.is_file():
                    fail(f"{case} missing frozen file: {target}")
                print(f"FROZEN_FILE PASS {case}/{name}")
                total += 1
        if manifest.get("sourceHistoryPath"):
            path = resolve_ref(root, folder, manifest["sourceHistoryPath"])
            actual = hashlib.sha256(path.read_bytes()).hexdigest()
            if actual.lower() != manifest["sourceHistorySha256"].lower():
                fail(f"{case} sourceHistory SHA mismatch: expected={manifest['sourceHistorySha256']} actual={actual}")
            print(f"MANIFEST_SHA PASS {case}/{manifest['sourceHistoryPath']} sha256:{actual}")
            total += 1
        total += visit(root, folder, expected.get("verificationEvidence"), f"{case}.verificationEvidence")
        total += visit(root, folder, expected.get("authoringEvidence"), f"{case}.authoringEvidence")
    print(f"EVIDENCE_PATHS PASS checks={total}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    args = parser.parse_args()
    try:
        check(args.root)
    except Exception as exc:
        print(f"EVIDENCE_PATHS FAIL: {exc}")
        raise SystemExit(1)
