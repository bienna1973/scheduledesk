#!/usr/bin/env python3
"""Verify the two authorized CORE-M0-01 frozen Golden envelopes.

This verifier validates archived Request/Result consistency only.  It is not a
CPM implementation and does not approve semantics outside BASELINE-CORE-A.
"""
from __future__ import annotations

import hashlib
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "scripts"))
import verify_golden_candidate_hash as canonical  # noqa: E402

CASES = {
    "GD-001": {
        "input": "sha256:5f970c287dd472e3d0a1dc02d425916cd0c6786da4991efc90018a31dee9835d",
        "output": "sha256:3bc76af4397feb9765570053e00511d1ab4ac21e725b1fe711613d71b73c47a3",
        "candidateFiles": {
            "fixture.json": "0467871ded40c154695b39140aff3520d1178e56eeacdfcfc3eec15a6eda9d14",
            "expected.json": "62f6cf8fa0248b1ebe0416c72cf223db8c26cdeab41d2a58ac2770dbe7bd69eb",
            "manifest.json": "56b3da41fbcbb6cf77b04b2617e06cb9f6c363ddd3593cca12a9b87aa71351e9",
        },
    },
    "GD-044-v1": {
        "input": "sha256:368a00393f8d580e600a0eb8c3e7f01821ff88cb6c6c10e3746643e729cf3d6c",
        "output": "sha256:35608b429ba0c83aacb7ef958e20cedda61206fb14cca21c6044f2403fd76d7d",
        "candidateFiles": {
            "fixture.json": "80f0f574996343569a78904be6378fdc93a7c90df84d309b805cc62ea3b4e7c1",
            "expected.json": "0a0b8af5fd528c6ec583a1172b53aea8da17721431bfb1a8441857e69efc0683",
            "manifest.json": "5b159a4784a639b395af5fddbe6f557aeee6f63fc0fc1bf094eb8d26faa4cb9b",
        },
    },
}

RULES = "CORE-M0-01-BASELINE-P0-1.0.0"
SUPPORT = ("BASELINE-CORE-A", "1.0.0")
REQUEST_SCHEMA = "ScheduleCalculationRequest-1.0.0"
RESULT_SCHEMA = "ScheduleCalculationResult-1.0.1"
HASH = ("CORE-CANONICAL", "1.0.1")
REVIEW = ROOT / "docs/reviews/CORE-M0-01-GOLDEN-FREEZE-01B-独立审核记录.md"
REVIEW_HASH = "90c1ea4752daaaa0b1aab6e1ca188f2cd44f55826348839a15bed759343231e8"
RECALCULATOR = ROOT / "docs/reviews/CORE-M0-01-GOLDEN-FREEZE-01B-独立复算.py"
RECALCULATOR_HASH = "a747bd540cbe58f1e3f2b78561f5d65f112405685b48f6f53c88da8cf8b91df2"
APPROVAL = ROOT / "docs/approvals/CORE-M0-01-GOLDEN-FREEZE-02-APPROVAL.md"


def fail(message: str) -> None:
    raise AssertionError(message)


def digest_file(path: pathlib.Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def require_reference(base: pathlib.Path, relative: str, target: pathlib.Path, label: str) -> None:
    resolved = (base / relative).resolve()
    if resolved != target.resolve() or not resolved.is_file():
        fail(f"{label}: invalid relative reference {relative!r}")


def verify_case(case_id: str, rules: dict[str, object]) -> None:
    candidate_dir = ROOT / "docs/golden-fixtures/freeze-candidates-1.0.1" / case_id
    frozen_dir = ROOT / "docs/golden-fixtures/frozen-1.0.1" / case_id
    for name, expected_sha in rules["candidateFiles"].items():
        if digest_file(candidate_dir / name) != expected_sha:
            fail(f"{case_id}: historical candidate changed: {name}")

    fixture = canonical.read_json(frozen_dir / "fixture.json")
    expected = canonical.read_json(frozen_dir / "expected.json")
    manifest = canonical.read_json(frozen_dir / "manifest.json")
    candidate_fixture = canonical.read_json(candidate_dir / "fixture.json")
    candidate_expected = canonical.read_json(candidate_dir / "expected.json")
    candidate_manifest = canonical.read_json(candidate_dir / "manifest.json")
    request = fixture["request"]
    result = expected["result"]

    if fixture["fixtureStatus"] != "Frozen":
        fail(f"{case_id}: fixture is not Frozen")
    if expected["state"] != "Frozen" or expected["readyForFreeze"] is not True or expected["frozen"] is not True:
        fail(f"{case_id}: Expected lifecycle mismatch")
    if manifest["state"] != "Frozen" or manifest["readyForFreeze"] is not True or manifest["frozen"] is not True:
        fail(f"{case_id}: Manifest lifecycle mismatch")
    if candidate_fixture["fixtureStatus"] != "PendingIndependentReview":
        fail(f"{case_id}: Candidate fixture lifecycle changed")
    if candidate_expected["state"] != "PendingIndependentReview" or candidate_expected["readyForFreeze"] is not False or candidate_expected["frozen"] is not False:
        fail(f"{case_id}: Candidate Expected lifecycle changed")
    if candidate_manifest["state"] != "PendingIndependentReview" or candidate_manifest["frozen"] is not False:
        fail(f"{case_id}: Candidate Manifest lifecycle changed")

    if fixture["fixtureSchema"] != "GoldenFixture-1.0.1" or expected["expectedSchemaVersion"] != "GoldenExpected-1.0.1":
        fail(f"{case_id}: fixture or Expected schema mismatch")
    if request["requestSchemaVersion"] != REQUEST_SCHEMA or result["resultSchemaVersion"] != RESULT_SCHEMA:
        fail(f"{case_id}: Request/Result version mismatch")
    if request["rulesVersion"] != RULES or result["rulesVersion"] != RULES:
        fail(f"{case_id}: rules version mismatch")
    if (request["supportProfileId"], request["supportProfileVersion"]) != SUPPORT:
        fail(f"{case_id}: support profile mismatch")
    if (request["hashProfileId"], request["hashProfileVersion"]) != HASH:
        fail(f"{case_id}: hash profile mismatch")
    if result.get("calculationStatus") != "Computed" or "quality" in result or "candidateQuality" in result:
        fail(f"{case_id}: CalculationStatus/Quality contract mismatch")

    input_hash = canonical.digest(request)
    output_hash = canonical.digest({"hashProfileId": HASH[0], "hashProfileVersion": HASH[1], "inputHash": input_hash, "result": result})
    if input_hash != rules["input"] or output_hash != rules["output"]:
        fail(f"{case_id}: authorized Hash differs")
    if expected["integrity"] != {"inputHash": input_hash, "coreOutputHash": output_hash, "profileStatus": "PUBLISHED_PROFILE_HASH_NOT_GOLDEN_FREEZE"}:
        fail(f"{case_id}: Expected integrity envelope mismatch")
    if manifest["inputHash"] != input_hash or manifest["coreOutputHash"] != output_hash:
        fail(f"{case_id}: Manifest Hash mismatch")

    # Freezing changes only envelope metadata and fixture lifecycle, never Request/Result.
    if candidate_fixture["request"] != request or candidate_expected["result"] != result:
        fail(f"{case_id}: Request or authoritative Result changed while freezing")
    if candidate_manifest["inputHash"] != input_hash or candidate_manifest["coreOutputHash"] != output_hash:
        fail(f"{case_id}: Candidate authoritative hashes changed")

    evidence = expected["verificationEvidence"]
    frozen_review = evidence["frozenIndependentReviewEvidence"]
    require_reference(frozen_dir, frozen_review["artifactPath"], REVIEW, f"{case_id} independent review")
    require_reference(frozen_dir, frozen_review["recomputationScriptPath"], RECALCULATOR, f"{case_id} recomputation script")
    if frozen_review["artifactSha256"] != REVIEW_HASH or digest_file(REVIEW) != REVIEW_HASH:
        fail(f"{case_id}: independent review SHA-256 mismatch")
    if frozen_review["recomputationScriptSha256"] != RECALCULATOR_HASH or digest_file(RECALCULATOR) != RECALCULATOR_HASH:
        fail(f"{case_id}: recomputation script SHA-256 mismatch")
    require_reference(frozen_dir, evidence["frozenApproval"]["recordPath"], APPROVAL, f"{case_id} approval")
    require_reference(frozen_dir, manifest["approvalRecordPath"], APPROVAL, f"{case_id} manifest approval")
    require_reference(frozen_dir, manifest["frozenIndependentReviewArtifact"]["path"], REVIEW, f"{case_id} manifest review")
    if manifest["frozenIndependentReviewArtifact"]["sha256"] != REVIEW_HASH:
        fail(f"{case_id}: manifest independent-review SHA-256 mismatch")
    if manifest["frozenIndependentReviewArtifact"]["recomputationScriptSha256"] != RECALCULATOR_HASH:
        fail(f"{case_id}: manifest recomputation SHA-256 mismatch")
    print(f"{case_id}=PASS InputHash={input_hash} CoreOutputHash={output_hash}")


def main() -> None:
    if not APPROVAL.is_file() or not REVIEW.is_file() or not RECALCULATOR.is_file():
        fail("missing approval or independent-review evidence")
    for case_id, case_rules in CASES.items():
        verify_case(case_id, case_rules)
    print("PASS: frozen lifecycle, versions, authorized hashes, independent-review references, approval references, and immutable Candidate Request/Result")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(f"FAIL: {exc}", file=sys.stderr)
        raise SystemExit(1)
