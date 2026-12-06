#!/usr/bin/env python3
"""Build/check the limited 1.0.0 and revised 1.0.1 Golden freeze-candidate packages.

Candidate source fixtures and Expected files are read-only historical inputs.
Generated formal-profile packages are written only when absent or byte-identical.
"""
from __future__ import annotations
import argparse
import copy
import hashlib
import json
import pathlib
import sys
import unicodedata

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "scripts"))
import verify_golden_candidate_hash as canonical  # noqa: E402

SOURCE = ROOT / "docs/golden-fixtures/r2-draft"
OUTPUT = ROOT / "docs/golden-fixtures/freeze-candidates-1.0.0"
OUTPUT_R101 = ROOT / "docs/golden-fixtures/freeze-candidates-1.0.1"
REVIEW_RELATIVE = "../../../reviews/CORE-M0-01-GOLDEN-FREEZE-01-独立复审结论.md"
REVIEW_FILE = ROOT / "docs/reviews/CORE-M0-01-GOLDEN-FREEZE-01-独立复审结论.md"
REVIEW_SHA256 = "1be0d1b77287b96a5d1cd4613d98bf4bb8fedb382f88e02d218543a363295d03"
CASES = ("GD-001", "GD-044-v1")
RULES = "CORE-M0-01-BASELINE-P0-1.0.0"
SUPPORT_ID, SUPPORT_VERSION = "BASELINE-CORE-A", "1.0.0"
HASH_ID, HASH_VERSION = "CORE-CANONICAL", "1.0.0"
REQUEST_SCHEMA = "ScheduleCalculationRequest-1.0.0"
RESULT_SCHEMA = "ScheduleCalculationResult-1.0.0"
RESULT_SCHEMA_R101 = "ScheduleCalculationResult-1.0.1"
HASH_VERSION_R101 = "1.0.1"

def load(path: pathlib.Path):
    return canonical.read_json(path)

def dump(value) -> bytes:
    return json.dumps(value, ensure_ascii=False, indent=2, allow_nan=False).encode("utf-8") + b"\n"

def fail(message):
    raise AssertionError(message)

def _independent_normalize(value, member_name=None):
    """Second implementation of the published canonical projection for cross-checking hashes."""
    if isinstance(value, str):
        return unicodedata.normalize("NFC", value)
    if value is None or isinstance(value, bool):
        return value
    if isinstance(value, int):
        if not -(2**63) <= value <= 2**63 - 1:
            fail("independent canonicalizer: Int64 overflow")
        return value
    if isinstance(value, float):
        fail("independent canonicalizer: floating point forbidden")
    if isinstance(value, dict):
        out = {}
        for key, child in value.items():
            normalized_key = unicodedata.normalize("NFC", key)
            if normalized_key in out:
                fail("independent canonicalizer: duplicate NFC key")
            out[normalized_key] = _independent_normalize(child, normalized_key)
        return out
    if isinstance(value, list):
        items = [_independent_normalize(child) for child in value]
        selectors = {
            "calendars": lambda x: x["calendarId"], "activities": lambda x: x["taskId"],
            "relationships": lambda x: x["relationId"], "constraints": lambda x: x["constraintId"],
            "analysisTargets": lambda x: x["scopeId"], "actuals": lambda x: x.get("actualId", ""),
            "remainingWorkRecords": lambda x: x.get("recordId", ""), "excludedInputs": lambda x: x.get("inputId", ""),
            "syntheticSourceRecords": lambda x: x["recordId"],
            "resolvedWorkIntervals": lambda x: (x["startUtcEpochSeconds"], x["endUtcEpochSeconds"]),
            "resolvedIntervalsUsed": lambda x: (x["start"]["utcEpochSeconds"], x["endExclusive"]["utcEpochSeconds"]),
            "scopeResults": lambda x: x["scopeId"], "tasks": lambda x: x["taskId"],
            "drivingPaths": lambda x: tuple(x["taskIds"]), "milestones": lambda x: x["milestoneId"],
            "effectiveRelationships": lambda x: x["relationId"], "effectiveConstraints": lambda x: x["constraintId"],
            "calendarEvidence": lambda x: x["calendarId"], "validationChecks": lambda x: x["check"],
            "floatEvidence": lambda x: x["metric"], "items": lambda x: (x.get("code", ""), x.get("severity", ""), tuple(x.get("affectedIds", []))),
        }
        lexical_sets = {"sessions", "scopeMembershipTaskIds", "affectedIds", "excludedSemantics", "unsupportedSemantics", "drivingForScopeIds"}
        canonical_sets = {"diagnostics", "forwardEvidence", "backwardEvidence"}
        if member_name in selectors:
            items.sort(key=selectors[member_name])
        elif member_name in lexical_sets or member_name in {"taskIds", "relationIds"}:
            if member_name in lexical_sets:
                items.sort()
        elif member_name in canonical_sets:
            items.sort(key=lambda x: json.dumps(x, ensure_ascii=False, sort_keys=True, separators=(",", ":")).encode("utf-8"))
        elif items:
            fail(f"independent canonicalizer: no ordering declared for array {member_name!r}")
        return items
    fail(f"independent canonicalizer: unsupported value {type(value).__name__}")

def independent_digest(value):
    normalized = _independent_normalize(value)
    raw = json.dumps(normalized, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False).encode("utf-8")
    return "sha256:" + hashlib.sha256(raw).hexdigest()

def formal_package(case: str):
    source_fixture = load(SOURCE / f"{case}.json")
    source_expected = load(SOURCE / "expected" / f"{case}.expected.json")
    fixture = {
        "fixtureId": case,
        "fixtureSchema": "GoldenFixture-1.0.0",
        "fixtureStatus": "ReadyForFreeze",
        "request": copy.deepcopy(source_fixture["request"]),
    }
    request = fixture["request"]
    request["requestSchemaVersion"] = REQUEST_SCHEMA
    request["rulesVersion"] = RULES
    request["supportProfileId"] = SUPPORT_ID
    request["supportProfileVersion"] = SUPPORT_VERSION
    request["hashProfileId"] = HASH_ID
    request["hashProfileVersion"] = HASH_VERSION

    result = copy.deepcopy(source_expected["result"])
    result["resultSchemaVersion"] = RESULT_SCHEMA
    result["rulesVersion"] = RULES
    result["supportProfileId"] = SUPPORT_ID
    result["supportProfileVersion"] = SUPPORT_VERSION
    result["calculationStatus"] = result.pop("candidateStatus")
    result.pop("candidateQuality")
    # Validation checks are provenance for this Expected, not emitted diagnostic records.
    verification_checks = result["diagnostics"].get("validationChecks", [])
    result["diagnostics"] = result["diagnostics"].get("items", [])

    projection = {"hashProfileId": HASH_ID, "hashProfileVersion": HASH_VERSION,
                  "inputHash": canonical.digest(request), "result": result}
    core_hash = canonical.digest(projection)
    expected = {
        "expectedSchemaVersion": "GoldenExpected-1.0.0",
        "caseId": case,
        "state": "ReadyForFreeze",
        "readyForFreeze": True,
        "frozen": False,
        "requestIdentity": {
            "projectId": request["projectId"],
            "scheduleVersionId": request["scheduleVersionId"],
            "requestSchemaVersion": REQUEST_SCHEMA,
            "resultSchemaVersion": RESULT_SCHEMA,
            "rulesVersion": RULES,
            "supportProfileId": SUPPORT_ID,
            "supportProfileVersion": SUPPORT_VERSION,
            "hashProfileId": HASH_ID,
            "hashProfileVersion": HASH_VERSION,
        },
        "independentReviewEvidence": {
            "basis": "User-attested prior ChatGPT independent review, as referenced in CORE-M0-01-GOLDEN-FREEZE-01.",
            "reviewArtifactInRepository": False,
            "scope": "The user states the prior review confirmed the dates, duration, TF/FF arithmetic and candidate-hash consistency; this package does not invent reviewer identity, signature, timestamp or transcript URL.",
        },
        "verificationEvidence": {
            "sourceCandidateExpected": f"../../r2-draft/expected/{case}.expected.json",
            "manualChecks": verification_checks,
            "diagnosticsEmitted": len(result["diagnostics"]),
            "note": "The positive fixture has no emitted diagnostics. Validation checks are recorded here and do not depend on an unapproved DiagnosticCode/Severity.",
        },
        "derivedDisplayQuality": {
            "value": "CompleteInDeclaredModel",
            "authority": "DERIVED_DISPLAY_ONLY",
            "basis": ["calculationStatus=Computed", "all required result fields present and valid"],
            "includedInResult": False,
            "includedInCoreOutputHash": False,
        },
        "result": result,
        "integrity": {
            "inputHash": projection["inputHash"],
            "coreOutputHash": core_hash,
            "profileStatus": "PUBLISHED_PROFILE_HASH_NOT_GOLDEN_FREEZE",
        },
    }
    manifest = {
        "packageSchemaVersion": "GoldenFreezeCandidatePackage-1.0.0",
        "caseId": case,
        "state": "ReadyForFreeze",
        "frozen": False,
        "files": ["fixture.json", "expected.json"],
        "sourceCandidateFixture": f"../../r2-draft/{case}.json",
        "sourceCandidateExpected": f"../../r2-draft/expected/{case}.expected.json",
        "rulesVersion": RULES,
        "supportProfile": {"id": SUPPORT_ID, "version": SUPPORT_VERSION},
        "hashProfile": {"id": HASH_ID, "version": HASH_VERSION},
        "inputHash": projection["inputHash"],
        "coreOutputHash": core_hash,
        "freezeAuthority": "Awaiting explicit Golden freeze approval",
    }
    return fixture, expected, manifest

def write_same_or_new(path: pathlib.Path, value):
    data = dump(value)
    if path.exists():
        if path.read_bytes() != data:
            fail(f"refusing to overwrite non-identical existing file: {path.relative_to(ROOT)}")
    else:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)

def check_package(case: str):
    fixture, expected, manifest = formal_package(case)
    package = OUTPUT / case
    paths = {"fixture": package / "fixture.json", "expected": package / "expected.json", "manifest": package / "manifest.json"}
    for key, value in (("fixture", fixture), ("expected", expected), ("manifest", manifest)):
        path = paths[key]
        if not path.exists():
            fail(f"missing package artifact: {path.relative_to(ROOT)} (run with --write)")
        if path.read_bytes() != dump(value):
            fail(f"package differs from deterministic source derivation: {path.relative_to(ROOT)}")
    expected_dir = paths["expected"].parent
    if not (expected_dir / expected["verificationEvidence"]["sourceCandidateExpected"]).resolve().is_file():
        fail(f"{case}: unresolved 1.0.0 candidate Expected reference")

    request = load(paths["fixture"])["request"]
    result = load(paths["expected"])["result"]
    if request["scheduleVersionId"] != result["scheduleVersionId"] or request["projectId"] != result["projectId"]:
        fail(f"{case}: Request/Result identity mismatch")
    if result["calculationStatus"] != "Computed" or "candidateQuality" in result or not isinstance(result["diagnostics"], list):
        fail(f"{case}: status/derived quality/diagnostic contract conflict")
    ih = canonical.digest(request)
    oh = canonical.digest({"hashProfileId": HASH_ID, "hashProfileVersion": HASH_VERSION,
                           "inputHash": ih, "result": result})
    if expected["integrity"]["inputHash"] != ih or expected["integrity"]["coreOutputHash"] != oh:
        fail(f"{case}: published-profile hash mismatch")
    if ih != independent_digest(request) or oh != independent_digest({"hashProfileId": HASH_ID, "hashProfileVersion": HASH_VERSION, "inputHash": ih, "result": result}):
        fail(f"{case}: independent canonical hash implementation disagrees")
    if expected["integrity"]["profileStatus"] != "PUBLISHED_PROFILE_HASH_NOT_GOLDEN_FREEZE" or expected["frozen"] is not False:
        fail(f"{case}: formal profile hash mislabeled as a frozen Golden")
    if expected["derivedDisplayQuality"]["includedInResult"] or expected["derivedDisplayQuality"]["includedInCoreOutputHash"]:
        fail(f"{case}: quality display leaked into authoritative result/hash")
    required_result = {"resultSchemaVersion", "projectId", "scheduleVersionId", "timeBasis", "rulesVersion",
                       "supportProfileId", "supportProfileVersion", "calculationStatus", "dataDate", "scopeResults",
                       "effectiveRelationships", "effectiveConstraints", "calendarEvidence", "excludedSemantics",
                       "unsupportedSemantics", "diagnostics"}
    if (not required_result.issubset(result) or set(result) - required_result - {"durationConversionEvidence"}
            or result["calculationStatus"] != "Computed" or result["diagnostics"]):
        fail(f"{case}: required result fields/status/diagnostics invalid")
    for scope in result["scopeResults"]:
        required_scope = {"scopeId", "targetTaskId", "targetEndpoint", "anchorBasis", "targetInstant",
                          "scopeMembershipTaskIds", "tasks", "drivingPaths", "milestones", "diagnostics"}
        if not required_scope.issubset(scope) or scope["diagnostics"]:
            fail(f"{case}: required Scope fields or diagnostics invalid")
        if set(scope) != required_scope:
            fail(f"{case}: unexpected Scope result field")
        for task in scope["tasks"]:
            required_task = {"taskId", "activityRevisionId", "nodeKind", "scopeMembership", "calendarId",
                             "calendarRevisionId", "durationSeconds", "es", "ef", "ls", "lf",
                             "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds",
                             "floatCandidateBasis", "forwardEvidence", "backwardEvidence", "floatEvidence"}
            if not required_task.issubset(task):
                fail(f"{case}: required Task fields missing")
            if set(task) - required_task - {"originalDuration", "sourceRecordId", "sourceRevisionId"}:
                fail(f"{case}: unexpected Task result field")
            if ("sourceRecordId" in task) != ("sourceRevisionId" in task):
                fail(f"{case}: task provenance fields must appear together")
            if task["durationSeconds"] is None or any(task[k] is None for k in ("es", "ef", "ls", "lf")):
                fail(f"{case}: completeness display cannot be derived from null required task values")

    candidate = load(SOURCE / "expected" / f"{case}.expected.json")
    old_result = candidate["result"]
    old_tasks = {t["taskId"]: t for s in old_result["scopeResults"] for t in s["tasks"]}
    new_tasks = {t["taskId"]: t for s in result["scopeResults"] for t in s["tasks"]}
    if old_tasks.keys() != new_tasks.keys():
        fail(f"{case}: task identity changed from Candidate Expected")
    numeric_fields = ("durationSeconds", "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds")
    instant_fields = ("es", "ef", "ls", "lf")
    for task_id, old in old_tasks.items():
        new = new_tasks[task_id]
        for field in numeric_fields:
            if old.get(field) != new.get(field):
                fail(f"{case}/{task_id}: {field} changed from Candidate Expected")
        for field in instant_fields:
            if old[field] != new[field]:
                fail(f"{case}/{task_id}: {field} changed from Candidate Expected")
    return ih, oh

def revised_package(case: str):
    """Create 1.0.1 by deriving from immutable 1.0.0 package, moving author notes out of Result."""
    source_package = OUTPUT / case
    fixture = load(source_package / "fixture.json")
    expected = load(source_package / "expected.json")
    manifest = load(source_package / "manifest.json")
    fixture["fixtureSchema"] = "GoldenFixture-1.0.1"
    # The available independent review was performed against 1.0.0, not this
    # versioned Result projection.  Do not promote 1.0.1 to ready status.
    fixture["fixtureStatus"] = "PendingIndependentReview"
    fixture["request"]["hashProfileVersion"] = HASH_VERSION_R101

    expected["expectedSchemaVersion"] = "GoldenExpected-1.0.1"
    expected["state"] = "PendingIndependentReview"
    expected["readyForFreeze"] = False
    expected["frozen"] = False
    result = expected["result"]
    result["resultSchemaVersion"] = RESULT_SCHEMA_R101
    result_notes = {"taskFloatNotes": [], "drivingPathNotes": []}
    for scope in result["scopeResults"]:
        for task in scope["tasks"]:
            note = {"taskId": task["taskId"]}
            if "floatCandidateBasis" in task:
                note["floatCandidateBasis"] = task.pop("floatCandidateBasis")
            if "floatEvidence" in task:
                note["floatEvidence"] = task.pop("floatEvidence")
            if len(note) > 1:
                result_notes["taskFloatNotes"].append(note)
        for path in scope["drivingPaths"]:
            note = {k: copy.deepcopy(path[k]) for k in ("taskIds", "relationIds") if k in path}
            for key in ("basis", "candidate"):
                if key in path:
                    note[key] = path.pop(key)
            if len(note) > 2:
                result_notes["drivingPathNotes"].append(note)

    expected["independentReviewEvidence"] = {
        "artifactPath": REVIEW_RELATIVE,
        "artifactSha256": REVIEW_SHA256,
        "summary": [
            "Independent pure-Python canonicalization reproduced both formal InputHash/CoreOutputHash values and the fixed-vector digest.",
            "Independent arithmetic confirmed the listed dates, 288-second conversion, and zero TF/FF for these limited C24/C5, FS+0, SNET, single-Finish cases.",
            "The review explicitly states this is not CPM-engine execution or Golden freeze approval.",
        ],
        "reviewerIdentityOrSignature": "Not stated in the source report",
        "approvalTimestamp": "Not stated in the source report",
    }
    expected["verificationEvidence"]["sourceCandidateExpected"] = f"../../r2-draft/expected/{case}.expected.json"
    expected["verificationEvidence"]["sourceFormalExpected1_0_0"] = f"../../freeze-candidates-1.0.0/{case}/expected.json"
    expected["verificationEvidence"]["resultContractRevision"] = "Removed Golden-authoring commentary fields from authoritative Result; preserved Float values, task IDs, relation IDs, and endpoint evidence. See 1.0.1 contract note."
    expected["verificationEvidence"]["movedOutOfResult"] = result_notes

    request = fixture["request"]
    ih = canonical.digest(request)
    oh = canonical.digest({"hashProfileId": HASH_ID, "hashProfileVersion": HASH_VERSION_R101,
                          "inputHash": ih, "result": result})
    expected["requestIdentity"]["resultSchemaVersion"] = RESULT_SCHEMA_R101
    expected["requestIdentity"]["hashProfileVersion"] = HASH_VERSION_R101
    expected["integrity"] = {"inputHash": ih, "coreOutputHash": oh,
                              "profileStatus": "PUBLISHED_PROFILE_HASH_NOT_GOLDEN_FREEZE"}

    manifest["packageSchemaVersion"] = "GoldenFreezeCandidatePackage-1.0.1"
    manifest["state"] = "PendingIndependentReview"
    manifest["frozen"] = False
    manifest["sourceFormalPackage1_0_0"] = f"../../freeze-candidates-1.0.0/{case}/"
    manifest["resultSchemaVersion"] = RESULT_SCHEMA_R101
    manifest["hashProfile"]["version"] = HASH_VERSION_R101
    manifest["inputHash"] = ih
    manifest["coreOutputHash"] = oh
    manifest["independentReviewArtifact"] = {"path": REVIEW_RELATIVE, "sha256": REVIEW_SHA256}
    manifest["resultContractChange"] = "Golden-authoring evidence removed from Result; authoritative task Float values and driver relation identities preserved."
    return fixture, expected, manifest

def check_package_r101(case: str):
    fixture, expected, manifest = revised_package(case)
    package = OUTPUT_R101 / case
    paths = {"fixture": package / "fixture.json", "expected": package / "expected.json", "manifest": package / "manifest.json"}
    for key, value in (("fixture", fixture), ("expected", expected), ("manifest", manifest)):
        path = paths[key]
        if not path.exists():
            fail(f"missing 1.0.1 artifact: {path.relative_to(ROOT)} (run with --write)")
        if path.read_bytes() != dump(value):
            fail(f"1.0.1 artifact mismatch: {path.relative_to(ROOT)}")
    if not REVIEW_FILE.exists() or hashlib.sha256(REVIEW_FILE.read_bytes()).hexdigest() != REVIEW_SHA256:
        fail("independent review artifact missing or SHA-256 changed")
    request = load(paths["fixture"]) ["request"]
    expected_doc = load(paths["expected"])
    result = expected_doc["result"]
    if not (expected_doc["verificationEvidence"]["sourceCandidateExpected"]):
        fail(f"{case}: Candidate Expected reference missing")
    if request["projectId"] != result["projectId"] or request["scheduleVersionId"] != result["scheduleVersionId"]:
        fail(f"{case}: Manifest/Fixture/Expected project-version identity mismatch")
    if fixture["fixtureId"] != expected_doc["caseId"] or manifest["caseId"] != expected_doc["caseId"]:
        fail(f"{case}: package/Fixture/Expected CaseId mismatch")
    if fixture["fixtureStatus"] != expected_doc["state"] or manifest["state"] != expected_doc["state"] or manifest["frozen"] != expected_doc["frozen"]:
        fail(f"{case}: package/Fixture/Expected lifecycle state mismatch")
    if manifest["rulesVersion"] != request["rulesVersion"] or manifest["supportProfile"] != {"id": request["supportProfileId"], "version": request["supportProfileVersion"]}:
        fail(f"{case}: Manifest rules/support identity mismatch")
    if manifest["hashProfile"] != {"id": request["hashProfileId"], "version": request["hashProfileVersion"]}:
        fail(f"{case}: Manifest hash-profile identity mismatch")
    if request["hashProfileVersion"] != HASH_VERSION_R101 or result["resultSchemaVersion"] != RESULT_SCHEMA_R101:
        fail(f"{case}: 1.0.1 profile/result version mismatch")
    if expected_doc["independentReviewEvidence"]["artifactSha256"] != REVIEW_SHA256:
        fail(f"{case}: Expected review evidence hash mismatch")
    expected_dir = paths["expected"].parent
    for key in ("sourceCandidateExpected", "sourceFormalExpected1_0_0"):
        ref = expected_doc["verificationEvidence"][key]
        if not (expected_dir / ref).resolve().is_file():
            fail(f"{case}: unresolved Expected evidence path {key}: {ref}")
    if (expected_dir / expected_doc["independentReviewEvidence"]["artifactPath"]).resolve() != REVIEW_FILE.resolve():
        fail(f"{case}: independent review path does not resolve to archived source report")
    if (expected_doc["state"] != "PendingIndependentReview"
            or expected_doc["readyForFreeze"] is not False
            or expected_doc["frozen"] is not False):
        fail(f"{case}: 1.0.1 lifecycle must remain pending independent review")
    ih = canonical.digest(request)
    oh = canonical.digest({"hashProfileId": HASH_ID, "hashProfileVersion": HASH_VERSION_R101,
                           "inputHash": ih, "result": result})
    if expected_doc["integrity"]["inputHash"] != ih or expected_doc["integrity"]["coreOutputHash"] != oh:
        fail(f"{case}: 1.0.1 formal Hash mismatch")
    if ih != independent_digest(request) or oh != independent_digest({"hashProfileId": HASH_ID, "hashProfileVersion": HASH_VERSION_R101, "inputHash": ih, "result": result}):
        fail(f"{case}: independent 1.0.1 canonical hash implementation disagrees")
    if manifest["inputHash"] != ih or manifest["coreOutputHash"] != oh:
        fail(f"{case}: Manifest/Expected Hash mismatch")
    manifest_dir = paths["manifest"].parent
    for key in ("sourceCandidateFixture", "sourceCandidateExpected"):
        if not (manifest_dir / manifest[key]).resolve().is_file():
            fail(f"{case}: unresolved Manifest evidence path {key}: {manifest[key]}")
    if (manifest_dir / manifest["independentReviewArtifact"]["path"]).resolve() != REVIEW_FILE.resolve():
        fail(f"{case}: Manifest independent-review path mismatch")
    candidate = load(OUTPUT / case / "expected.json")["result"]
    old_tasks = {t["taskId"]: t for s in candidate["scopeResults"] for t in s["tasks"]}
    new_tasks = {t["taskId"]: t for s in result["scopeResults"] for t in s["tasks"]}
    if old_tasks.keys() != new_tasks.keys():
        fail(f"{case}: Task identity changed")
    for task_id, old in old_tasks.items():
        new = new_tasks[task_id]
        for field in ("es", "ef", "ls", "lf", "durationSeconds", "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds"):
            if old[field] != new[field]:
                fail(f"{case}/{task_id}: authoritative numeric/date field changed: {field}")
        if any(k in new for k in ("floatCandidateBasis", "floatEvidence")):
            fail(f"{case}/{task_id}: authoring evidence remains in Result")
    projected_old = copy.deepcopy(candidate)
    for scope in projected_old["scopeResults"]:
        for task in scope["tasks"]:
            task.pop("floatCandidateBasis", None)
            task.pop("floatEvidence", None)
        for path in scope["drivingPaths"]:
            path.pop("candidate", None)
            path.pop("basis", None)
    projected_old["resultSchemaVersion"] = RESULT_SCHEMA_R101
    if projected_old != result:
        fail(f"{case}: fields outside the declared 1.0.1 projection changed")
    for old_scope, new_scope in zip(candidate["scopeResults"], result["scopeResults"]):
        old_drivers = [{"taskIds": p["taskIds"], "relationIds": p["relationIds"]} for p in old_scope["drivingPaths"]]
        new_drivers = new_scope["drivingPaths"]
        if old_drivers != new_drivers or any("candidate" in p or "basis" in p for p in new_drivers):
            fail(f"{case}: driving path identity or authoring metadata mismatch")
    def has_authoring_metadata(value):
        if isinstance(value, dict):
            for k, v in value.items():
                if "candidate" in k.lower(): return True
                if isinstance(v, str) and ("candidate" in v.lower() or "no independent cpm engine" in v.lower()): return True
                if has_authoring_metadata(v): return True
        elif isinstance(value, list):
            return any(has_authoring_metadata(v) for v in value)
        return False
    if has_authoring_metadata(result):
        fail(f"{case}: candidate authoring metadata remains in authoritative Result")
    return ih, oh

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--write", action="store_true", help="write absent 1.0.1 package files; never overwrite differing files")
    args = parser.parse_args()
    vector = b'{"activities":[{"durationSeconds":288,"taskId":"A"}],"projectId":"P","timeBasis":"BaselineNetwork"}'
    vector_hash = "sha256:" + hashlib.sha256(vector).hexdigest()
    if canonical.canonical_bytes({"activities": [{"durationSeconds": 288, "taskId": "A"}], "projectId": "P", "timeBasis": "BaselineNetwork"}) != vector:
        fail("fixed canonical vector bytes mismatch")
    hash_doc = (ROOT / "docs/CORE-M0-01-CANONICAL-HASH-PROFILE-1.0.0.md").read_text(encoding="utf-8")
    if f"```text\n{vector.decode('utf-8')}\n```" not in hash_doc:
        fail("published document vector differs from canonical raw bytes")
    print(f"fixed-vector-sha256={vector_hash}")
    for case in CASES:
        fixture, expected, manifest = formal_package(case)
        package = OUTPUT / case
        if args.write:
            write_same_or_new(package / "fixture.json", fixture)
            write_same_or_new(package / "expected.json", expected)
            write_same_or_new(package / "manifest.json", manifest)
        ih, oh = check_package(case)
        print(f"{case}.InputHash={ih}")
        print(f"{case}.CoreOutputHash={oh}")
        print(f"{case}.status=PASS; ReadyForFreeze=true; Frozen=false")
        fixture101, expected101, manifest101 = revised_package(case)
        package101 = OUTPUT_R101 / case
        if args.write:
            write_same_or_new(package101 / "fixture.json", fixture101)
            write_same_or_new(package101 / "expected.json", expected101)
            write_same_or_new(package101 / "manifest.json", manifest101)
        ih101, oh101 = check_package_r101(case)
        print(f"{case}.1.0.1.InputHash={ih101}")
        print(f"{case}.1.0.1.CoreOutputHash={oh101}")
        print(f"{case}.1.0.1.status=PASS; ReadyForFreeze=false; Frozen=false; PendingIndependentReview")
    print("PASS: historical 1.0.0 hashes, 1.0.1 schema/projection, archived review evidence, cross-file paths, manifest/fixture/expected consistency, unchanged numeric and relationship evidence")

if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(f"FAIL: {exc}", file=sys.stderr)
        raise SystemExit(1)
