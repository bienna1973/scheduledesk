#!/usr/bin/env python3
"""Reproduce A2 baseline validation from a clean Git checkout or a review bundle.

The verifier makes a private source copy, overlays only hash-bound evidence bytes
from the committed evidence archive, then runs the frozen validators, independent
math checks, Python gates, .NET Release build, 109-case core suite, and CLI checks.
It never edits the supplied source root.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

FROZEN_COMMIT = "f671140665a155fb6d78703538fb41b68a946132"
SOURCE_COMMIT = "5af311aabd10fc5e68346bf90a7f7b876f4244c3"
FROZEN_TAG = "core-m0-01/golden-a2-v1.1.0-gd016b-gd026-2"
SOURCE_TAG = "core-m0-04/a2-source-baseline-1.0.0"
EVIDENCE_DIR = Path("docs/verification-evidence/a2-baseline-repro-01")
COPY_DIRS = ("docs", "scripts", "src", "tests", "tools")
COPY_FILES = (
    "AGENTS.md", "ScheduleDesk.sln", "Directory.Build.props", "global.json",
    "NuGet.config", ".editorconfig", ".gitignore", "README.md",
)
IGNORE_DIRS = {".git", ".vs", "bin", "obj", "__pycache__", "deliveries", "repro-logs"}


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def run_command(name: str, command: list[str], cwd: Path, log_dir: Path) -> str:
    print(f"\n=== {name} ===")
    print("COMMAND", subprocess.list2cmdline(command))
    env = os.environ.copy()
    env["DOTNET_CLI_UI_LANGUAGE"] = "en-US"
    env["VSLANG"] = "1033"
    p = subprocess.run(command, cwd=cwd, env=env, text=True, encoding="utf-8", errors="replace", capture_output=True)
    output = p.stdout + ("\n[stderr]\n" + p.stderr if p.stderr else "")
    (log_dir / f"{name}.log").write_text(
        f"COMMAND: {subprocess.list2cmdline(command)}\nEXIT: {p.returncode}\n\n{output}",
        encoding="utf-8",
    )
    if p.stdout:
        print(p.stdout, end="")
    if p.stderr:
        print(p.stderr, file=sys.stderr, end="")
    if p.returncode:
        raise RuntimeError(f"{name} failed with exit code {p.returncode}")
    print(f"{name}: PASS")
    return p.stdout


def git_check(root: Path, log_dir: Path) -> None:
    git_marker = root / ".git"
    if not git_marker.exists():
        print("GIT_OBJECT_CHECK: SKIPPED (source package has no .git; use clean-worktree logs for object proof)")
        return
    def git(*args: str) -> str:
        p = subprocess.run(["git", "-C", str(root), *args], text=True, capture_output=True)
        if p.returncode:
            raise RuntimeError(f"git {' '.join(args)} failed: {p.stderr}")
        return p.stdout.strip()

    git(f"cat-file", "-e", f"{FROZEN_COMMIT}^{{commit}}")
    git("cat-file", "-e", f"{SOURCE_COMMIT}^{{commit}}")
    if git("rev-parse", f"{FROZEN_TAG}^{{}}") != FROZEN_COMMIT:
        raise RuntimeError("frozen tag target mismatch")
    if git("rev-parse", f"{SOURCE_TAG}^{{}}") != SOURCE_COMMIT:
        raise RuntimeError("source tag target mismatch")
    parents = git("rev-list", "--parents", "-n", "1", SOURCE_COMMIT).split()
    if parents != [SOURCE_COMMIT, FROZEN_COMMIT]:
        raise RuntimeError(f"unexpected source commit parent chain: {parents}")
    protected = (
        "docs/golden-fixtures/frozen-1.0.1",
        "docs/golden-fixtures/frozen-1.1.0",
        "docs/contracts",
    )
    p = subprocess.run(["git", "-C", str(root), "diff", "--quiet", FROZEN_COMMIT, SOURCE_COMMIT, "--", *protected])
    if p.returncode:
        raise RuntimeError("Frozen Golden or formal contract trees changed between baseline commits")
    paths = git("diff-tree", "--no-commit-id", "--name-only", "-r", SOURCE_COMMIT).splitlines()
    if len(paths) != 18:
        raise RuntimeError(f"A2 source archive expected 18 paths, found {len(paths)}")
    status = git("status", "--porcelain", "--untracked-files=no")
    if status:
        raise RuntimeError(f"clean validation worktree has tracked modifications: {status}")
    result = (
        f"FROZEN_COMMIT={FROZEN_COMMIT}\nSOURCE_COMMIT={SOURCE_COMMIT}\n"
        f"FROZEN_TAG={FROZEN_TAG} -> {FROZEN_COMMIT}\nSOURCE_TAG={SOURCE_TAG} -> {SOURCE_COMMIT}\n"
        f"SOURCE_PARENT={parents[1]}\nSOURCE_ARCHIVE_PATHS={len(paths)}\n"
        "PROTECTED_GOLDEN_AND_CONTRACT_DIFF=0\nCLEAN_TRACKED_WORKTREE=PASS\n"
    )
    (log_dir / "Git-baseline-objects.log").write_text(result, encoding="utf-8")
    print(result, end="")


def copy_source(root: Path, destination: Path) -> None:
    for name in COPY_DIRS:
        source = root / name
        if source.is_dir():
            shutil.copytree(
                source,
                destination / name,
                ignore=lambda _path, names: [n for n in names if n in IGNORE_DIRS],
            )
    for name in COPY_FILES:
        source = root / name
        if source.is_file():
            shutil.copy2(source, destination / name)
    if not (destination / "ScheduleDesk.sln").is_file():
        raise FileNotFoundError("source root does not contain ScheduleDesk.sln")


def restore_evidence(source: Path, destination: Path, log_dir: Path) -> int:
    evidence_folder = source / EVIDENCE_DIR
    index_path = evidence_folder / "evidence-index.json"
    archive_path = evidence_folder / "hash-bound-evidence.zip"
    index = json.loads(index_path.read_text(encoding="utf-8-sig"))
    archive_digest = sha(archive_path.read_bytes())
    if archive_digest != index["archiveSha256"]:
        raise RuntimeError(f"evidence archive SHA mismatch: {archive_digest}")
    review_info = index["reviewInputZip"]
    review_path = evidence_folder / review_info["file"]
    if sha(review_path.read_bytes()) != review_info["sha256"]:
        raise RuntimeError("uploaded ChatGPT review ZIP SHA mismatch")
    with zipfile.ZipFile(review_path) as review_zip:
        if review_zip.testzip() is not None:
            raise RuntimeError("uploaded ChatGPT review ZIP CRC failure")
    restored: list[str] = []
    with zipfile.ZipFile(archive_path) as archive:
        if archive.testzip() is not None:
            raise RuntimeError("hash-bound evidence ZIP CRC failure")
        expected_members = {"payload/" + item["repoPath"] for item in index["files"]}
        if set(archive.namelist()) != expected_members:
            raise RuntimeError("evidence archive member list does not match its index")
        for item in index["files"]:
            member = "payload/" + item["repoPath"]
            data = archive.read(member)
            actual = sha(data)
            if actual != item["sha256"]:
                raise RuntimeError(f"attachment hash mismatch: {item['repoPath']}")
            target = (destination / item["repoPath"]).resolve()
            if not target.is_relative_to(destination.resolve()):
                raise RuntimeError(f"unsafe evidence target: {item['repoPath']}")
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
            restored.append(f"{item['repoPath']} sha256:{actual} origin={item['captureOrigin']}")
    (log_dir / "restored-evidence-bytes.log").write_text("\n".join(restored) + "\n", encoding="utf-8")
    print(f"EVIDENCE_RESTORE PASS files={len(restored)} archiveSha256={archive_digest}")
    return len(restored)


def execute(source_root: Path, log_dir: Path) -> None:
    source_root = source_root.resolve()
    log_dir.mkdir(parents=True, exist_ok=True)
    git_check(source_root, log_dir)
    with tempfile.TemporaryDirectory(prefix="a2-baseline-repro-") as tmp:
        validation_root = Path(tmp)
        copy_source(source_root, validation_root)
        restored = restore_evidence(source_root, validation_root, log_dir)

        python = sys.executable
        commands: list[tuple[str, list[str]]] = [
            ("evidence-paths", [python, "scripts/verify_a2_evidence_paths.py", "--root", str(validation_root)]),
            ("frozen-a1", [python, "scripts/verify_frozen_golden.py"]),
            ("frozen-a2", [python, "scripts/verify_a2_frozen_goldens.py", "--root", str(validation_root)]),
            ("independent-network", [python, "scripts/verify_a2_independent_math.py", "--root", str(validation_root)]),
            ("hash-gates-normal", [python, "scripts/test_a2_hash_gate.py", "--data", str(validation_root / "docs/golden-fixtures/frozen-1.1.0")]),
            ("hash-gates-optimized", [python, "-O", "scripts/test_a2_hash_gate.py", "--data", str(validation_root / "docs/golden-fixtures/frozen-1.1.0")]),
        ]
        for name, command in commands:
            run_command(name, command, validation_root, log_dir)

        run_command("dotnet-sdk", ["dotnet", "--version"], validation_root, log_dir)
        build_out = run_command("dotnet-release-build", ["dotnet", "build", "ScheduleDesk.sln", "-c", "Release"], validation_root, log_dir)
        if re.search(r"\b[1-9]\d* Error\(s\)", build_out):
            raise RuntimeError("Release build log reports non-zero errors")
        run_command(
            "dotnet-release-core-tests-build",
            ["dotnet", "build", "tests/ScheduleDesk.Scheduling.Tests/ScheduleDesk.Scheduling.Tests.csproj", "-c", "Release"],
            validation_root,
            log_dir,
        )
        run_command(
            "dotnet-release-cli-build",
            ["dotnet", "build", "tools/ScheduleDesk.Scheduling.Cli/ScheduleDesk.Scheduling.Cli.csproj", "-c", "Release"],
            validation_root,
            log_dir,
        )
        core_out = run_command(
            "csharp-109-tests",
            ["dotnet", "run", "--project", "tests/ScheduleDesk.Scheduling.Tests/ScheduleDesk.Scheduling.Tests.csproj", "-c", "Release", "--no-build"],
            validation_root,
            log_dir,
        )
        match = re.search(r"RESULT:\s*(\d+) passed,\s*(\d+) failed\.", core_out)
        if not match or int(match.group(1)) != 109 or int(match.group(2)) != 0:
            raise RuntimeError("core regression did not report exactly 109 passed and 0 failed")
        run_command("cli-six-status-tests", [python, "scripts/verify_a2_cli_status_align.py"], validation_root, log_dir)
        (log_dir / "reproduction-summary.json").write_text(
            json.dumps({"status": "PASS", "restoredEvidenceFiles": restored, "csharpPassed": 109, "csharpFailed": 0}, indent=2),
            encoding="utf-8",
        )
        print("BASELINE_REPRO PASS csharp=109/109 four-goldens=evidence+engine-verifier cli=6/6")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--log-dir", type=Path, default=None)
    args = parser.parse_args()
    selected_root = args.root.resolve()
    selected_logs = args.log_dir.resolve() if args.log_dir else selected_root / "repro-logs"
    try:
        execute(selected_root, selected_logs)
    except Exception as exc:
        print(f"BASELINE_REPRO FAIL: {exc}", file=sys.stderr)
        raise SystemExit(1)
