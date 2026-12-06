#!/usr/bin/env python3
"""Portable launcher for the two retained A2 independent network reviews."""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

CASES = (
    ("GD-016b", "02_GD-016b候选审核资料"),
    ("GD-026-2", "03_GD-026-2候选审核资料"),
)


def run(root: Path) -> None:
    root = root.resolve()
    with tempfile.TemporaryDirectory(prefix="a2-independent-network-") as tmp:
        review_root = Path(tmp)
        for case, folder_name in CASES:
            source = root / "docs" / "golden-fixtures" / "frozen-1.1.0" / case
            fixture = json.loads((source / "fixture.json").read_text(encoding="utf-8-sig"))
            expected = json.loads((source / "expected.json").read_text(encoding="utf-8-sig"))
            rows = []
            for scope in expected["result"]["scopeResults"]:
                for task in scope["tasks"]:
                    null_reason = "OutOfScope" if task.get("scopeMembership") == "OutOfScope" else None
                    rows.append({
                        "scopeId": scope["scopeId"],
                        "taskId": task["taskId"],
                        "ES": (task["es"] or {}).get("localDateTime"),
                        "EF": (task["ef"] or {}).get("localDateTime"),
                        "LS": (task["ls"] or {}).get("localDateTime"),
                        "LF": (task["lf"] or {}).get("localDateTime"),
                        "startFloatSeconds": task.get("startFloatSeconds"),
                        "finishFloatSeconds": task.get("finishFloatSeconds"),
                        "totalFloatSeconds": task.get("totalFloatSeconds"),
                        "freeFloatSeconds": task.get("freeFloatSeconds"),
                        "nullReason": null_reason,
                    })
            case_dir = review_root / folder_name
            case_dir.mkdir(parents=True)
            (case_dir / "fixture.json").write_text(json.dumps(fixture, ensure_ascii=False), encoding="utf-8")
            (case_dir / "expected-candidate.json").write_text(json.dumps({"tasks": rows}, ensure_ascii=False), encoding="utf-8")

        scripts = (
            root / "docs/golden-fixtures/frozen-1.1.0/GD-016b/evidence/independent-network-review.py",
            root / "docs/golden-fixtures/frozen-1.1.0/GD-026-2/evidence/independent-network-review.py",
        )
        for script in scripts:
            if not script.is_file():
                raise FileNotFoundError(f"missing historical independent review script: {script}")
            command = [sys.executable, str(script), str(review_root)]
            result = subprocess.run(command, cwd=root, text=True, encoding="utf-8", errors="replace", capture_output=True)
            print("COMMAND", subprocess.list2cmdline(command))
            if result.stdout:
                print(result.stdout, end="")
            if result.stderr:
                print(result.stderr, file=sys.stderr, end="")
            if result.returncode:
                raise RuntimeError(f"independent review failed: {script.name}, exit={result.returncode}")
        print("PORTABLE_NETWORK_REVIEWS PASS scripts=2 cases=2")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    args = parser.parse_args()
    run(args.root)
