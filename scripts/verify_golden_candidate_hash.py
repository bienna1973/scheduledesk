#!/usr/bin/env python3
"""Verify candidate-only canonical fingerprints for selected Golden fixtures."""
from __future__ import annotations
import argparse, hashlib, json, pathlib, sys, unicodedata, decimal, datetime, re

ROOT = pathlib.Path(__file__).resolve().parents[1]
FIXTURES = ROOT / "docs/golden-fixtures/r2-draft"
EXPECTED = FIXTURES / "expected"
REQUEST_FIELDS = {
    "requestSchemaVersion", "projectId", "scheduleVersionId", "sourceVersionKind",
    "sourceContentHash", "purpose", "rulesVersion", "supportProfileId",
    "supportProfileVersion", "hashProfileId", "hashProfileVersion", "projectTimeZoneId",
    "timeZoneRulesVersion", "instantQuantum", "durationQuantum", "lagQuantum",
    "projectEarliestStart", "calendarCoverageStart", "calendarCoverageEndExclusive",
    "dataDate", "calendars", "activities", "relationships", "constraints",
    "analysisTargets", "actuals", "remainingWorkRecords", "excludedInputs",
    "scheduleVersionIdentityKind", "timeBasis", "timeZoneResolution",
    "constraintAuthority", "syntheticSourceRecords",
}
ARRAY_KEYS = {
    "calendars": lambda x: x["calendarId"],
    "activities": lambda x: x["taskId"],
    "relationships": lambda x: x["relationId"],
    "constraints": lambda x: x["constraintId"],
    "analysisTargets": lambda x: x["scopeId"],
    "actuals": lambda x: x.get("actualId", ""),
    "remainingWorkRecords": lambda x: x.get("recordId", ""),
    "excludedInputs": lambda x: x.get("inputId", ""),
    "syntheticSourceRecords": lambda x: x["recordId"],
    "resolvedWorkIntervals": lambda x: (x["startUtcEpochSeconds"], x["endUtcEpochSeconds"]),
    "resolvedIntervalsUsed": lambda x: (x["start"]["utcEpochSeconds"], x["endExclusive"]["utcEpochSeconds"]),
    "sessions": lambda x: x,
    "scopeMembershipTaskIds": lambda x: x,
    "affectedIds": lambda x: x,
    "excludedSemantics": lambda x: x,
    "unsupportedSemantics": lambda x: x,
    "scopeResults": lambda x: x["scopeId"],
    "tasks": lambda x: x["taskId"],
    "drivingPaths": lambda x: tuple(x["taskIds"]),
    "milestones": lambda x: x["milestoneId"],
    "items": lambda x: (x.get("code", ""), x.get("severity", ""), tuple(x.get("affectedIds", []))),
    "effectiveRelationships": lambda x: x["relationId"],
    "effectiveConstraints": lambda x: x["constraintId"],
    "calendarEvidence": lambda x: x["calendarId"],
    "diagnostics": lambda x: canonical_bytes(x),
    "validationChecks": lambda x: x["check"],
    "floatEvidence": lambda x: x["metric"],
    "drivingForScopeIds": lambda x: x,
    "forwardEvidence": lambda x: canonical_bytes(x),
    "backwardEvidence": lambda x: canonical_bytes(x),
}

def reject_pairs(pairs):
    result = {}
    for k, v in pairs:
        if k in result:
            raise ValueError(f"duplicate JSON key: {k}")
        result[k] = v
    return result

def no_float(_):
    raise ValueError("JSON floating-point numbers are forbidden; encode Decimal as a string")

def read_json(path):
    return parse_json(path.read_text(encoding="utf-8"))

def parse_json(text):
    return json.loads(text, object_pairs_hook=reject_pairs, parse_float=no_float, parse_constant=no_float)

DECIMAL_TEXT = re.compile(r"-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?\Z")

def parse_decimal_text(value):
    if not isinstance(value, str) or not DECIMAL_TEXT.fullmatch(value):
        raise ValueError(f"invalid Decimal text: {value!r}")
    return decimal.Decimal(value)

def parse_second_instant(value):
    parsed = datetime.datetime.fromisoformat(value)
    if parsed.tzinfo is None or parsed.utcoffset() is None:
        raise ValueError("instant must include an explicit UTC offset")
    if parsed.microsecond:
        raise ValueError("instant is not aligned to whole-second quantum")
    epoch = parsed.timestamp()
    if not epoch.is_integer():
        raise ValueError("instant is not an integral Unix second")
    return int(epoch)

def expect_reject(label, action):
    try:
        action()
    except (ValueError, decimal.InvalidOperation):
        return
    raise AssertionError(f"invalid input was accepted: {label}")

def invalid_input_checks():
    for bad in ("1e2", "+1", "01", ".5", "1.", "NaN", "Infinity", " 1"):
        expect_reject(f"Decimal {bad}", lambda bad=bad: parse_decimal_text(bad))
    expect_reject("fractional-second instant", lambda: parse_second_instant("2027-01-05T08:00:00.1+08:00"))
    expect_reject("duplicate JSON property", lambda: parse_json('{"taskId":"A","taskId":"B"}'))
    expect_reject("NFC-colliding JSON properties", lambda: normalize({"é": 1, "e\u0301": 2}))
    expect_reject("Int64 overflow", lambda: normalize(2**63))
    expect_reject("Int64 underflow", lambda: normalize(-(2**63)-1))

def normalize(value, array_name=None):
    if isinstance(value, str):
        return unicodedata.normalize("NFC", value)
    if value is None or isinstance(value, bool):
        return value
    if isinstance(value, int):
        if value < -(2**63) or value > 2**63 - 1:
            raise ValueError("integer outside signed Int64")
        return value
    if isinstance(value, float):
        raise ValueError("floating-point value is forbidden")
    if isinstance(value, list):
        vals = [normalize(v) for v in value]
        if array_name not in ARRAY_KEYS and array_name not in {"taskIds", "relationIds"}:
            raise ValueError(f"array {array_name!r} has no declared stable ordering")
        key = ARRAY_KEYS.get(array_name)
        if key:
            try:
                vals.sort(key=key)
            except (KeyError, TypeError) as e:
                raise ValueError(f"array {array_name} lacks stable sort key") from e
            keys = [key(v) for v in vals]
            if len(keys) != len(set(keys)):
                raise ValueError(f"array {array_name} has duplicate stable keys")
        return vals
    if isinstance(value, dict):
        out = {}
        for raw_key, v in value.items():
            k = unicodedata.normalize("NFC", raw_key)
            if k in out:
                raise ValueError("Unicode NFC creates duplicate property key")
            out[k] = normalize(v, k)
        return out
    raise ValueError(f"unsupported JSON type: {type(value).__name__}")

def canonical_bytes(value):
    normalized = normalize(value)
    return json.dumps(normalized, ensure_ascii=False, sort_keys=True, separators=(",", ":"),
                      allow_nan=False).encode("utf-8")

def digest(value):
    return "sha256:" + hashlib.sha256(canonical_bytes(value)).hexdigest()

def fixed_vector_check():
    vector = {"activities": [{"durationSeconds": 288, "taskId": "A"}],
              "projectId": "P", "timeBasis": "BaselineNetwork"}
    expected_bytes = b'{"activities":[{"durationSeconds":288,"taskId":"A"}],"projectId":"P","timeBasis":"BaselineNetwork"}'
    expected_hash = "sha256:d38cfb2875e7127c9ac69c5e40b3677db0fc0c804fe17ba9a4367d355831b6ab"
    if canonical_bytes(vector) != expected_bytes or digest(vector) != expected_hash:
        raise AssertionError("fixed canonical byte/hash vector mismatch")
    reordered = {"timeBasis": "BaselineNetwork", "projectId": "P",
                 "activities": [{"taskId": "A", "durationSeconds": 288}]}
    if digest(reordered) != expected_hash:
        raise AssertionError("property order changed fingerprint")
    changed = {"activities": [{"durationSeconds": 289, "taskId": "A"}],
               "projectId": "P", "timeBasis": "BaselineNetwork"}
    if digest(changed) == expected_hash:
        raise AssertionError("semantic duration change did not change fingerprint")
    array_a = {"activities": [{"taskId": "B", "durationSeconds": 2}, {"durationSeconds": 1, "taskId": "A"}]}
    array_b = {"activities": [{"durationSeconds": 1, "taskId": "A"}, {"taskId": "B", "durationSeconds": 2}]}
    if digest(array_a) != digest(array_b):
        raise AssertionError("stable-ID array ordering or nested property ordering changed fingerprint")
    if digest({"duration": "1.0"}) == digest({"duration": "1.00"}):
        raise AssertionError("original Decimal scale/value was not retained in fingerprint")
    return expected_bytes, expected_hash

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--check-stored", action="store_true", help="assert stored candidate fingerprints match recalculation")
    args = parser.parse_args()
    invalid_input_checks()
    vector_bytes, vector_hash = fixed_vector_check()
    print(f"fixed-vector-bytes={vector_bytes.decode('utf-8')}")
    print(f"fixed-vector-sha256={vector_hash}")
    for case in ("GD-001", "GD-044-v1"):
        fixture = read_json(FIXTURES / f"{case}.json")
        req = fixture["request"]
        if set(req) != REQUEST_FIELDS:
            raise AssertionError(f"{case}: Request fields differ from explicit whitelist; missing={sorted(REQUEST_FIELDS-set(req))}, extra={sorted(set(req)-REQUEST_FIELDS)}")
        if "inputHash" in req or "coreOutputHash" in req:
            raise AssertionError(f"{case}: hash self-reference in Request")
        source_records = {x["recordId"]: x for x in req["syntheticSourceRecords"]}
        if len(source_records) != len(req["syntheticSourceRecords"]) or any(not x.get("revisionId") for x in source_records.values()):
            raise AssertionError(f"{case}: synthetic source identity/revision missing or duplicate")
        if any(not x.get("synthetic") or not x.get("notExternalEvidence") for x in source_records.values()):
            raise AssertionError(f"{case}: synthetic provenance mislabeled as external")
        if req["projectEarliestStart"].get("sourceRecordId") not in source_records:
            raise AssertionError(f"{case}: ProjectEarliestStart source record unresolved")
        for activity in req["activities"]:
            if activity["originalDuration"].get("sourceRecordId") not in source_records or activity.get("sourceRecordId") not in source_records:
                raise AssertionError(f"{case}: activity source record unresolved")
        for relation in req["relationships"]:
            if relation.get("sourceArtifactRef") not in source_records or relation["originalLag"].get("sourceRecordId") not in source_records:
                raise AssertionError(f"{case}: relationship source record unresolved")
        for constraint in req["constraints"]:
            if constraint.get("sourceRecordId") not in source_records or constraint.get("sourceArtifactRef") not in source_records:
                raise AssertionError(f"{case}: constraint source record unresolved")
        for target in req["analysisTargets"]:
            if target.get("targetSourceRef") and target["targetSourceRef"].get("artifactId") not in source_records:
                raise AssertionError(f"{case}: target source record unresolved")
        for activity in req["activities"]:
            od = activity["originalDuration"]
            val = parse_decimal_text(od["value"])
            seconds = val * (decimal.Decimal(od.get("projectMinutesPerWorkingDay", 0)) * 60 if od["unit"] == "WorkingDay" else 60 if od["unit"] == "Minute" else 1)
            if seconds != decimal.Decimal(activity["calculationDurationSeconds"]):
                raise AssertionError(f"{case}: duration conversion mismatch")
        for relation in req["relationships"]:
            lag = relation["originalLag"]
            seconds = parse_decimal_text(lag["value"]) * decimal.Decimal(lag["conversionBasis"]["secondsPerUnitNumerator"]) / decimal.Decimal(lag["conversionBasis"]["secondsPerUnitDenominator"])
            if seconds != decimal.Decimal(relation["lagSeconds"]):
                raise AssertionError(f"{case}: lag conversion mismatch")
        expected = read_json(EXPECTED / f"{case}.expected.json")
        result_fields = {"resultSchemaVersion", "projectId", "scheduleVersionId", "timeBasis", "rulesVersion",
                         "supportProfileId", "supportProfileVersion", "candidateStatus", "candidateQuality",
                         "dataDate", "scopeResults", "effectiveRelationships", "effectiveConstraints",
                         "calendarEvidence", "durationConversionEvidence", "excludedSemantics", "unsupportedSemantics", "diagnostics"}
        result = expected["result"]
        if not set(result).issubset(result_fields) or not {"resultSchemaVersion", "projectId", "scheduleVersionId", "timeBasis", "candidateStatus", "candidateQuality", "scopeResults", "diagnostics"}.issubset(result):
            raise AssertionError(f"{case}: candidate result fields outside explicit CoreOutputHash whitelist")
        ih = digest(req)
        output_projection = {"hashProfileId": req["hashProfileId"],
                             "hashProfileVersion": req["hashProfileVersion"],
                             "inputHash": ih,
                             "result": expected["result"]}
        oh = digest(output_projection)
        print(f"{case}.InputHashCandidate={ih}")
        print(f"{case}.CoreOutputHashCandidate={oh}")
        if expected.get("state") != "CandidateExpected" or expected.get("frozen") is not False:
            raise AssertionError(f"{case}: expected status/freeze flag incorrect")
        if expected.get("readyForFreeze") is not False or expected.get("candidateDerivation", {}).get("statusAndDiagnosticsAreCandidates") is not True:
            raise AssertionError(f"{case}: candidate status/quality must remain explicitly unapproved")
        scope_required = {"scopeId", "targetTaskId", "targetEndpoint", "anchorBasis", "targetInstant", "scopeMembershipTaskIds", "tasks", "drivingPaths", "milestones", "diagnostics"}
        for scope in result["scopeResults"]:
            if set(scope) != scope_required:
                raise AssertionError(f"{case}: scope result fields differ from candidate whitelist")
            for task in scope["tasks"]:
                required_task = {"taskId", "activityRevisionId", "nodeKind", "scopeMembership", "calendarId", "calendarRevisionId", "durationSeconds", "es", "ef", "ls", "lf", "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds", "floatCandidateBasis", "forwardEvidence", "backwardEvidence", "floatEvidence"}
                if not required_task.issubset(task) or set(task) - required_task - {"originalDuration", "sourceRecordId", "sourceRevisionId"}:
                    raise AssertionError(f"{case}: task result fields differ from candidate whitelist")
                if ("sourceRecordId" in task) != ("sourceRevisionId" in task):
                    raise AssertionError(f"{case}: task source record and revision must appear together")
                if any(task[x] != 0 for x in ("startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds")):
                    raise AssertionError(f"{case}: expected candidate Float values are not zero")
        def verify_instants(value):
            if isinstance(value, dict):
                if "localDateTime" in value and "utcEpochSeconds" in value:
                    if parse_second_instant(value["localDateTime"]) != value["utcEpochSeconds"]:
                        raise AssertionError(f"{case}: expected UTC/local instant mismatch")
                for child in value.values(): verify_instants(child)
            elif isinstance(value, list):
                for child in value: verify_instants(child)
        verify_instants(req)
        verify_instants(result)
        times = {t["taskId"]: (t["es"]["localDateTime"], t["ef"]["localDateTime"], t["ls"]["localDateTime"], t["lf"]["localDateTime"])
                 for scope in result["scopeResults"] for t in scope["tasks"]}
        if case == "GD-001":
            acts = req["activities"]
            if times.get(acts[0]["taskId"]) != ("2027-01-05T08:00:00+08:00", "2027-01-05T16:00:00+08:00", "2027-01-05T08:00:00+08:00", "2027-01-05T16:00:00+08:00"):
                raise AssertionError("GD-001 activity A dates differ from manual candidate")
            if times.get(acts[1]["taskId"]) != ("2027-01-05T16:00:00+08:00", "2027-01-05T20:00:00+08:00", "2027-01-05T16:00:00+08:00", "2027-01-05T20:00:00+08:00"):
                raise AssertionError("GD-001 activity B dates differ from manual candidate")
            if len(result["effectiveRelationships"]) != 1 or result["effectiveRelationships"][0]["kind"] != "FS":
                raise AssertionError("GD-001 missing FS effective relation evidence")
            if len(result["effectiveConstraints"]) != 1 or result["effectiveConstraints"][0]["kind"] != "SNET":
                raise AssertionError("GD-001 missing SNET constraint evidence")
        else:
            task = result["scopeResults"][0]["tasks"][0]
            if task["originalDuration"]["value"] != "0.01" or task["durationSeconds"] != 288:
                raise AssertionError("GD-044-v1 duration conversion candidate mismatch")
            if times[task["taskId"]] != ("2027-01-04T08:00:00+08:00", "2027-01-04T08:04:48+08:00", "2027-01-04T08:00:00+08:00", "2027-01-04T08:04:48+08:00"):
                raise AssertionError("GD-044-v1 date candidate mismatch")
        for cal in req["calendars"]:
            hinput = {k: cal[k] for k in ("calendarKey", "timeZoneId", "ruleDefinitionFromExistingCaseSpec", "coverageStart", "coverageEndExclusive", "resolvedWorkIntervals", "calendarRuleVersion", "utcOffsetProcessingBasis")}
            expected_calendar_hash = "sha256:" + hashlib.sha256(canonical_bytes(hinput)).hexdigest()
            if cal["contentHash"] != expected_calendar_hash:
                raise AssertionError(f"{case}: resolved calendar content hash mismatch")
        if args.check_stored:
            values = expected["integrityCandidates"]
            if values.get("inputHash") != ih or values.get("coreOutputHash") != oh:
                raise AssertionError(f"{case}: stored candidate hash mismatch")
            if values.get("inputHashStatus") != "CANDIDATE_NOT_APPROVED" or values.get("coreOutputHashStatus") != "CANDIDATE_NOT_APPROVED":
                raise AssertionError(f"{case}: candidate hash is mislabeled")
    negative = read_json(FIXTURES / "GD-044-v1-precision-reject-draft.json")
    nr = negative["request"]
    source = nr["activities"][0]["originalDuration"]
    exact = decimal.Decimal(source["value"]) * decimal.Decimal(source["projectMinutesPerWorkingDay"]) * 60
    if exact != decimal.Decimal("28.8") or nr["activities"][0]["calculationDurationSeconds"] is not None:
        raise AssertionError("precision negative fixture does not preserve 28.8-second rejection input")
    if negative["candidateDiagnostic"].get("codeStatus") != "PROPOSED_NOT_APPROVED" or negative["expected"].get("frozen") is not False:
        raise AssertionError("negative diagnostic/status was incorrectly frozen")
    if negative["candidateDiagnostic"].get("severityStatus") != "PROPOSED_NOT_APPROVED":
        raise AssertionError("negative diagnostic severity was incorrectly approved")
    nrecords = {x["recordId"] for x in nr["syntheticSourceRecords"]}
    if nr["projectEarliestStart"].get("sourceRecordId") not in nrecords or source.get("sourceRecordId") not in nrecords:
        raise AssertionError("negative fixture synthetic provenance reference unresolved")
    if negative["candidateDiagnostic"].get("roundingApplied") is not False:
        raise AssertionError("negative precision fixture must reject without rounding")
    versions = [read_json(FIXTURES / f"{c}.json")["request"]["scheduleVersionId"] for c in ("GD-001", "GD-044-v1")] + [nr["scheduleVersionId"]]
    if len(versions) != len(set(versions)):
        raise AssertionError("selected positive/negative fixtures reuse ScheduleVersionId")
    print("precision-negative-exact-seconds=28.8; disposition=reject-without-rounding; diagnostic=proposed-not-approved")
    print("PASS: fixed vector, object/array order invariance, semantic sensitivity, Decimal scale and rejection, whole-second instant enforcement, duplicate-key rejection, Int64 bounds, request whitelist, candidate hashes, negative fixture")

if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(f"FAIL: {exc}", file=sys.stderr)
        sys.exit(1)
