#!/usr/bin/env python3
"""Compare persisted SQLite Result snapshots and hashes against all four Frozen Goldens."""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path


CASES = {
    "GD-001": "frozen-1.0.1/GD-001/expected.json",
    "GD-044-v1": "frozen-1.0.1/GD-044-v1/expected.json",
    "GD-016b": "frozen-1.1.0/GD-016b/expected.json",
    "GD-026-2": "frozen-1.1.0/GD-026-2/expected.json",
}


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repository-root", required=True, type=Path)
    parser.add_argument("--results-dir", required=True, type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    root, results_dir = args.repository_root.resolve(), args.results_dir.resolve()
    summary = read_json(results_dir / "persistence-summary.json")
    comparisons = []
    failed = False
    for case_id, fixture_relative in CASES.items():
        actual_envelope = read_json(results_dir / f"{case_id}.persisted-result.json")
        expected = read_json(root / "docs" / "golden-fixtures" / fixture_relative)
        expected_result = expected["result"]
        actual_result = actual_envelope["result"]
        run_result = summary["runs"][case_id]["result"]
        expected_hashes = expected.get("hashes", expected.get("integrity"))
        if expected_hashes is None:
            raise ValueError(f"Expected hash envelope is absent: {case_id}")
        mismatches = []
        if actual_result != expected_result:
            mismatches.append("full Result differs")
        checks = {
            "InputHash": expected_hashes.get("inputHash"),
            "CoreOutputHash": expected_hashes.get("coreOutputHash"),
        }
        for field, expected_hash in checks.items():
            if run_result.get(field) != expected_hash:
                mismatches.append(f"{field} differs")
        if actual_envelope.get("caseId") != case_id:
            mismatches.append("case identity differs")
        passed = not mismatches
        failed |= not passed
        comparisons.append({
            "caseId": case_id,
            "resultSchemaVersion": run_result.get("ResultSchemaVersion"),
            "resultFieldsMatch": actual_result == expected_result,
            "inputHash": run_result.get("InputHash"),
            "expectedInputHash": checks["InputHash"],
            "coreOutputHash": run_result.get("CoreOutputHash"),
            "expectedCoreOutputHash": checks["CoreOutputHash"],
            "mismatches": mismatches,
            "status": "PASS" if passed else "FAIL",
        })
        print(f"{'PASS' if passed else 'FAIL'} {case_id}: full Result and both formal hashes")
        for item in mismatches:
            print("  " + item)
    report = {"caseCount": len(comparisons), "passed": sum(x["status"] == "PASS" for x in comparisons),
              "failed": sum(x["status"] == "FAIL" for x in comparisons), "cases": comparisons}
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"RESULT: {'FAIL' if failed else 'PASS'} ({report['passed']}/4 complete Result comparisons, {report['failed']} failed)")
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
