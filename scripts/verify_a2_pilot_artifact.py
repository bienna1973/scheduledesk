"""Exercise the public offline validator over regenerated synthetic artifacts and mutations."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import subprocess
import sys


PROFILE_ARGS = ["--profile", "MSPDI-SYNTHETIC-RESULT-NULL-ERRATUM-1",
                "--scope", "Synthetic/Test-MSPDI-Pilot"]
ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "scripts" / "validate_a2_pilot_artifact.py"
SCHEMAS = ROOT / "docs" / "contracts" / "a2-1.1.0"


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read_json(path):
    return json.loads(path.read_bytes())


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")
    return path


def main():
    pilot, control_envelope, kit, output = map(Path, sys.argv[1:])
    output.mkdir()
    cases, runs = output / "Cases", output / "Runs"
    cases.mkdir()
    runs.mkdir()
    result, request, receipt, sqlite = (pilot / name for name in
                                       ("result.json", "request.json", "receipt.json", "snapshot.sqlite3"))
    immutable = [result, request, receipt, sqlite, control_envelope,
                 SCHEMAS / "ScheduleCalculationResult-1.1.0.schema.json",
                 SCHEMAS / "ScheduleCalculationRequest-1.1.0.schema.json"]
    baseline = {str(path): digest(path) for path in immutable}
    receipt_before = read_json(receipt)
    control_before = read_json(control_envelope)
    assert read_json(result) == receipt_before["result"]
    assert read_json(request) == receipt_before["request"]
    assert digest(result) == receipt_before["resultFileSha256"]
    assert digest(sqlite) == receipt_before["snapshot"]["databaseSha256"]
    original_receipt = read_json(kit / "A2_Reference" / "Pilot_Receipt.json")
    original_control = read_json(kit / "A2_Reference" / "Frozen_Control.json")
    for key in ("inputHash", "coreOutputHash", "resultFileSha256", "requestFileSha256"):
        assert receipt_before[key] == original_receipt[key], key
    assert control_before == original_control
    # The frozen CLI emits an envelope. Preserve it separately and extract its actual Result.
    control = write_json(cases / "control-result.json", control_before["result"])
    calls = []

    def run(name, expected, path=None, args=()):
        command = [sys.executable, "-B", str(SCRIPT), *([] if path is None else [str(path)]), *args]
        actual = subprocess.run(command, capture_output=True, timeout=30)
        (runs / f"{name}.stdout").write_bytes(actual.stdout)
        (runs / f"{name}.stderr").write_bytes(actual.stderr)
        write_json(runs / f"{name}.command.json", {"command": command, "exit": actual.returncode})
        assert actual.returncode == expected, (name, actual.returncode, actual.stdout[:1500], actual.stderr)
        assert not actual.stderr, (name, actual.stderr)
        parsed = json.loads(actual.stdout)
        if path is not None:
            assert parsed["sourceSha256"] == digest(path), name
        calls.append(name)
        return parsed

    definition = run("describe_profile", 0, args=["--describe-profile"])
    assert definition["version"] == PROFILE_ARGS[1] and definition["scope"] == PROFILE_ARGS[3]
    assert len(definition["rules"]) == 5 and sum(len(x["kinds"]) for x in definition["rules"]) == 24
    pilot_strict = run("pilot_strict", 2, result)
    assert pilot_strict["strict"]["errorCount"] == 51 and pilot_strict["compatibility"] is None
    pilot_profile = run("pilot_profile", 0, result, PROFILE_ARGS)
    assert pilot_profile["strict"] == pilot_strict["strict"]
    assert pilot_profile["compatibility"]["unwaivedErrors"] == []
    assert run("request_strict", 0, request, ["--document", "request"])["strict"]["errorCount"] == 0

    control_strict = run("control_strict", 2, control)
    control_profile = run("control_profile_negative_control", 2, control, PROFILE_ARGS)
    assert control_strict["strict"]["errorCount"] == 107
    assert control_profile["strict"] == control_strict["strict"]
    remaining = control_profile["compatibility"]["unwaivedErrors"]
    assert len(remaining) == 8
    assert all(row["path"][0] == "scopeResults" and row["path"][2] == "tasks" for row in remaining)
    assert {row["path"][-1] for row in remaining} == {
        "startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds"
    }
    table = {r["instancePath"][-1]: r["kinds"] for r in definition["rules"]}
    for artifact, strict_report in ((result, pilot_strict), (control, control_strict)):
        data = read_json(artifact)
        for err in strict_report["strict"]["errors"]:
            path = err["path"]
            if path[0] == "evidenceRecords":
                _, index, field = path
                item = data["evidenceRecords"][index]
                assert item[field] is None and item["kind"] in table[field], err
                assert err["schemaPath"] == ["properties", "evidenceRecords", "items", "properties", field, "type"]

    pristine = read_json(result)
    rows = pristine["evidenceRecords"]
    fs = next(i for i, row in enumerate(rows) if row["kind"] == "FSStartLowerBound")
    retreat = next(i for i, row in enumerate(rows) if row["kind"] == "ActivityDurationRetreat")
    assert rows[fs]["relationId"] is not None and rows[retreat]["scopeId"] is not None

    def mutate(name, change, expected_path, validator):
        data = deepcopy(pristine)
        change(data)
        path = write_json(cases / f"{name}.json", data)
        report = run(name, 2, path, PROFILE_ARGS)
        errors = report["compatibility"]["unwaivedErrors"]
        assert not report["compatibility"]["valid"]
        assert any(err["path"] == expected_path and err["validator"] == validator for err in errors), errors

    mutate("same_name_other_path", lambda x: x["scopeResults"][0].update(scopeId=None),
           ["scopeResults", 0, "scopeId"], "type")
    mutate("different_kind_for_scope", lambda x: x["evidenceRecords"][retreat].update(scopeId=None),
           ["evidenceRecords", retreat, "scopeId"], "not")
    mutate("same_kind_nonnullable_relation", lambda x: x["evidenceRecords"][fs].update(relationId=None),
           ["evidenceRecords", fs, "relationId"], "not")
    mutate("missing_required_nullable_field", lambda x: x["evidenceRecords"][fs].pop("seconds"),
           ["evidenceRecords", fs], "required")
    mutate("non_null_wrong_type", lambda x: x["evidenceRecords"][fs].update(seconds="0"),
           ["evidenceRecords", fs, "seconds"], "type")
    mutate("extra_evidence_property", lambda x: x["evidenceRecords"][fs].update(unexpected=None),
           ["evidenceRecords", fs], "additionalProperties")
    mutate("missing_kind", lambda x: x["evidenceRecords"][fs].pop("kind"),
           ["evidenceRecords", fs], "required")
    mutate("unknown_kind", lambda x: x["evidenceRecords"][fs].update(kind="UnexpectedKind"),
           ["evidenceRecords", fs, "kind"], "enum")
    mutate("alias_kind_not_waived", lambda x: x["evidenceRecords"][fs].update(kind="CalendarStartAdjustment"),
           ["evidenceRecords", fs, "scopeId"], "not")
    mutate("wrong_evidence_array_type", lambda x: x.update(evidenceRecords={}), ["evidenceRecords"], "type")
    mutate("other_instant_constraint", lambda x: x["evidenceRecords"][fs]["boundInstant"].update(originalOffset="+09:00"),
           ["evidenceRecords", fs, "boundInstant", "originalOffset"], "const")

    legal = deepcopy(pristine)
    for err in pilot_strict["strict"]["errors"]:
        _, index, field = err["path"]
        legal["evidenceRecords"][index][field] = 0 if field in {"lagSeconds", "seconds"} else "legal-non-null"
    legal_path = write_json(cases / "legal-non-null.json", legal)
    assert run("legal_non_null_strict", 0, legal_path)["strict"]["errorCount"] == 0
    assert run("legal_non_null_profile", 0, legal_path, PROFILE_ARGS)["compatibility"]["valid"]

    fraction = cases / "inexact-fraction.json"
    fractional = deepcopy(pristine)
    fractional["evidenceRecords"][fs]["seconds"] = "INEXACT_FRACTION"
    fraction.write_bytes(json.dumps(fractional).replace('"INEXACT_FRACTION"', '1.00000000000000000001').encode())
    assert run("nonintegral_numeric_value", 2, fraction, PROFILE_ARGS)["compatibility"]["unwaivedErrorCount"] == 1

    wrong_schema = cases / "wrong-frozen-schema.json"
    wrong_schema.write_bytes(immutable[-2].read_bytes() + b"\n")
    for name, args, reason in (
        ("unknown_profile_version", ["--profile", "UNKNOWN", "--scope", PROFILE_ARGS[3]], "Unknown"),
        ("missing_scope", PROFILE_ARGS[:2], "explicit --scope"),
        ("wrong_scope", [*PROFILE_ARGS[:2], "--scope", "Production"], "explicit --scope"),
        ("strict_fingerprint_mismatch", ["--schema", str(wrong_schema)], "fingerprint"),
        ("profile_fingerprint_mismatch", [*PROFILE_ARGS, "--schema", str(wrong_schema)], "fingerprint"),
    ):
        fault = run(name, 3, result, args)
        assert reason in fault["inputError"]
    assert "requires Result mode" in run("profile_cannot_apply_to_request", 3, request,
                                        ["--document", "request", *PROFILE_ARGS])["inputError"]

    for name, raw, reason in (
        ("duplicate_nested_property", result.read_bytes().replace(b'"relationId":null', b'"relationId":"alternate","relationId":null', 1), "Duplicate"),
        ("duplicate_escaped_property", b'{"kind":1,"k\\u0069nd":2}', "Duplicate"),
        ("illegal_json_constant", b'{"evidenceRecords":[NaN]}', "Illegal JSON"),
        ("invalid_json", b'{"evidenceRecords": [}', "Expecting"),
    ):
        path = cases / f"{name}.json"
        assert raw != result.read_bytes()
        path.write_bytes(raw)
        assert reason in run(name, 3, path, PROFILE_ARGS)["inputError"]

    after = {str(path): digest(path) for path in immutable}
    receipt_after = read_json(receipt)
    assert baseline == after
    for key in ("inputHash", "coreOutputHash"):
        assert receipt_before[key] == receipt_after[key]
    write_json(output / "Artifact-Integrity.json", {
        "before": baseline, "after": after,
        "pilotFormalHashes": {key: receipt_after[key] for key in ("inputHash", "coreOutputHash")},
        "frozenControlFormalHashes": {key: control_before[key] for key in ("inputHash", "coreOutputHash")},
        "originalKitReproduction": True,
    })
    print(f"PASS {len(calls)} validator invocations; pilot 51/0, control 107/8, Request strict 0.")


if __name__ == "__main__":
    main()
