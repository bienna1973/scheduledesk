"""Exercise the real synthetic import pilot and independently reopen its SQLite output."""

from concurrent.futures import ThreadPoolExecutor
from datetime import datetime
import hashlib
import json
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import uuid


PROJECT = "21800000-b1f1-4bac-8095-ff8f19063422"
VERSION = "c21dcc15-3915-4dc7-a122-7164d7737255"
OTHER_PROJECT = "31800000-b1f1-4bac-8095-ff8f19063422"
OTHER_VERSION = "d21dcc15-3915-4dc7-a122-7164d7737255"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    cli, kit, evidence = [Path(x).resolve() for x in sys.argv[1:]]
    evidence.mkdir()
    inputs = evidence / "Inputs"
    shutil.copytree(kit, inputs)
    runs = evidence / "Runs"
    runs.mkdir()
    xml, config, review = [inputs / name for name in ("plan.xml", "config.json", "confirmed.json")]
    options = {
        "dataOrigin": "Synthetic/Test", "projectId": PROJECT, "scheduleVersionId": VERSION,
        "anchor": "2026-11-02T10:00:00+08:00", "targetUid": 7, "targetFinish": "2026-11-02T12:00:00+08:00",
    }
    input_hashes = {}
    calls = []

    def inventory(path):
        return {x.relative_to(path).as_posix(): sha(x.read_bytes()) if x.is_file() else "directory"
                for x in sorted(path.rglob("*"))}

    def save(name, data):
        path = inputs / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data if isinstance(data, bytes) else (json.dumps(data, indent=2) + "\n").encode())
        return path

    primary = save("options.json", options)

    def run(label, *args):
        command = ["dotnet", str(cli), *map(str, args)]
        result = subprocess.run(command, cwd=evidence, capture_output=True, timeout=45)
        (runs / f"{label}.stdout").write_bytes(result.stdout)
        (runs / f"{label}.stderr").write_bytes(result.stderr)
        (runs / f"{label}.json").write_text(json.dumps({"command": command, "exit": result.returncode}, indent=2), encoding="utf-8")
        calls.append(label)
        return result

    def parsed(result, expected, outcome):
        assert result.returncode == expected, (result.returncode, result.stderr, result.stdout[:1500])
        report = json.loads(result.stdout)
        assert report["outcome"] == outcome and report["production"] is False and report["dataOrigin"] == "Synthetic/Test"
        return report

    def verify(label, opts=primary):
        return parsed(run(label, xml, config, review, opts), 0, "Computed")

    def parent(name):
        path = evidence / name
        path.mkdir()
        return path

    def commit(label, destination, source=xml, cfg=config, record=review, opts=primary, confirmation="Synthetic/Test"):
        return run(label, "commit-synthetic", source, cfg, record, opts, destination, confirmation)

    def reject(label, destination, status, **kwargs):
        before = inventory(destination)
        result = commit(label, destination, **kwargs)
        assert result.returncode == status, (label, result.stderr, result.stdout[:1500])
        after = inventory(destination)
        assert after == before, (label, before, after)
        input_hashes[label] = {"outputBefore": before, "outputAfter": after}
        return result

    initial_inputs = inventory(inputs)
    before_verify = inventory(evidence)
    first = verify("verify")
    assert first["snapshot"] is first["publishedDirectory"] is None
    assert not any(x.startswith(("pilot-", ".pilot-pending-")) for x in set(inventory(evidence)) - set(before_verify))
    assert first == verify("verify_repeated")
    bound = first["binding"]["digests"]
    assert bound["xmlSha256"] == sha(xml.read_bytes())
    assert bound["configurationSha256"] == sha(config.read_bytes())
    assert bound["reviewSha256"] == sha(review.read_bytes())
    assert bound["optionsSha256"] == sha(primary.read_bytes())
    assert bound["dossierSha256"] == sha((inputs / "dossier.json").read_bytes())
    assert first["request"]["sourceContentHash"] == "sha256:" + bound["xmlSha256"]
    assert first["request"]["constraints"] == []
    assert first["request"]["projectEarliestStart"]["localDateTime"] == options["anchor"]
    assert first["request"]["analysisTargets"][0]["targetDate"]["localDateTime"] == options["targetFinish"]
    assert first["request"]["projectTimeZoneId"] == "UTC+08:00"
    identities = {t["sourceUid"]: t["taskId"] for t in first["taskMap"]}
    assert len(set(identities.values())) == 3
    for uid, identity in identities.items():
        assert identity == str(uuid.uuid5(uuid.UUID(PROJECT), f"ScheduleDesk/MSPDI/Task/{uid}"))
    assert [(x["predecessorUid"], x["successorUid"]) for x in first["sourceRelations"]] == [(42, 7), (99, 42)]
    assert {(x["predecessorTaskId"], x["successorTaskId"], x["lagSeconds"], x["kind"])
            for x in first["request"]["relationships"]} == {
        (identities[42], identities[7], 0, "FS"), (identities[99], identities[42], 0, "FS"),
    }

    scope = first["result"]["scopeResults"][0]
    assert scope["targetTaskId"] == identities[7]
    computed = {t["taskId"]: t for t in scope["tasks"]}
    # 90 + 3663 + 7 = 3760 s. Anchor 10:00. Finish target 12:00 gives 7200 - 3760 = 3440 s.
    expectations = [
        (99, 90, "10:00:00", "10:01:30", "10:57:20", "10:58:50"),
        (42, 3663, "10:01:30", "11:02:33", "10:58:50", "11:59:53"),
        (7, 7, "11:02:33", "11:02:40", "11:59:53", "12:00:00"),
    ]
    rows = []
    for uid, duration, es, ef, ls, lf in expectations:
        actual = computed[identities[uid]]
        assert actual["durationSeconds"] == duration and actual["scopeMembership"] == "InScope"
        for field, clock in zip(("es", "ef", "ls", "lf"), (es, ef, ls, lf)):
            expected = f"2026-11-02T{clock}+08:00"
            assert actual[field]["localDateTime"] == expected
            assert actual[field]["utcEpochSeconds"] == int(datetime.fromisoformat(expected).timestamp())
        assert [actual[key] for key in ("startFloatSeconds", "finishFloatSeconds", "totalFloatSeconds", "freeFloatSeconds")] == [3440, 3440, 3440, 0]
        source = next(x for x in first["taskMap"] if x["sourceUid"] == uid)
        assert source["recordedStart"]["sourceValue"] != actual["es"]["localDateTime"]
        rows.append({"uid": uid, "sourceStart": source["recordedStart"]["sourceValue"],
                     "durationSeconds": duration, "es": es, "ef": ef, "ls": ls, "lf": lf, "tf": 3440, "ff": 0})
    assert scope["targetInstant"]["localDateTime"] == "2026-11-02T12:00:00+08:00"
    assert scope["earliestAchievableInstant"]["localDateTime"] == "2026-11-02T11:02:40+08:00"
    (evidence / "Hand-Calculation.json").write_text(json.dumps(rows, indent=2), encoding="utf-8")

    parent_one = parent("First-Output")
    committed = parsed(commit("commit", parent_one), 0, "Computed")
    assert committed["inputHash"] == first["inputHash"] and committed["coreOutputHash"] == first["coreOutputHash"]
    assert committed["request"] == first["request"] and committed["result"] == first["result"]

    def readback(label, report):
        root = Path(report["publishedDirectory"])
        db = root / "snapshot.sqlite3"
        request_data = (root / "request.json").read_bytes()
        result_data = (root / "result.json").read_bytes()
        assert {x.name for x in root.iterdir()} == {"snapshot.sqlite3", "receipt.json", "request.json", "result.json"}
        assert json.loads((root / "receipt.json").read_bytes()) == report
        assert sha(request_data) == report["requestFileSha256"] and sha(result_data) == report["resultFileSha256"]
        assert json.loads(request_data) == report["request"] and json.loads(result_data) == report["result"]
        before = sha(db.read_bytes())
        with sqlite3.connect(db.as_uri() + "?mode=ro", uri=True) as connection:
            assert connection.execute("PRAGMA user_version").fetchone() == (1,)
            assert connection.execute("PRAGMA integrity_check").fetchone() == ("ok",)
            assert connection.execute("PRAGMA foreign_key_check").fetchall() == []
            current_project = report["binding"]["options"]["projectId"]
            wrong_project = OTHER_PROJECT if current_project == PROJECT else PROJECT
            assert connection.execute("SELECT count(*) FROM Projects WHERE project_id=?", (wrong_project,)).fetchone() == (0,)
            assert connection.execute("SELECT count(*) FROM ScheduleVersions WHERE project_id=?", (wrong_project,)).fetchone() == (0,)
            assert connection.execute("SELECT count(*) FROM CalculationRuns WHERE project_id=?", (wrong_project,)).fetchone() == (0,)
            checks = {}
            for table in ("Projects", "ScheduleVersions", "CalculationRuns", "CalculationResults"):
                connection.row_factory = sqlite3.Row
                records = connection.execute(f"SELECT * FROM {table}").fetchall()
                assert len(records) == 1
                checks[table] = dict(records[0])
        version = checks["ScheduleVersions"]
        run_record = checks["CalculationRuns"]
        result = checks["CalculationResults"]
        assert before == report["snapshot"]["databaseSha256"] == sha(db.read_bytes())
        assert checks["Projects"]["data_origin"] == "Synthetic/Test" and version["name"] == "Synthetic/Test V0 Pilot"
        assert json.loads(version["source_reference"]) == report["binding"]
        assert version["source_schema_version"] == report["request"]["requestSchemaVersion"]
        assert version["request_json"].encode() == request_data
        assert version["request_content_sha256"] == "sha256:" + report["requestFileSha256"]
        assert result["result_json"].encode() == result_data
        assert run_record["outcome"] == result["calculation_status"] == "Computed"
        assert run_record["run_id"] == result["run_id"] == report["snapshot"]["run"]["runId"]
        assert result["input_hash"] == report["inputHash"] and result["core_output_hash"] == report["coreOutputHash"]
        assert version["project_id"] == run_record["project_id"] == report["binding"]["options"]["projectId"]
        assert version["schedule_version_id"] == run_record["schedule_version_id"] == report["binding"]["options"]["scheduleVersionId"]
        (runs / f"{label}.readback.json").write_text(json.dumps(checks, indent=2), encoding="utf-8")

    readback("commit", committed)
    reject("same_destination_refused", parent_one, 3)
    conflicting = save("same-id-different-anchor.json", {**options, "anchor": "2026-11-02T10:01:00+08:00"})
    reject("same_identity_changed_request_refused", parent_one, 3, opts=conflicting)
    again = parsed(commit("commit_independent_repeat", parent("Repeat-Output")), 0, "Computed")
    readback("repeat", again)
    for key in ("request", "result", "inputHash", "coreOutputHash", "requestFileSha256", "resultFileSha256", "binding", "taskMap"):
        assert again[key] == committed[key], key
    assert again["snapshot"]["run"]["runId"] != committed["snapshot"]["run"]["runId"]

    cross_options = save("cross-project.json", {**options, "projectId": OTHER_PROJECT, "scheduleVersionId": OTHER_VERSION})
    cross = parsed(commit("commit_cross_project", parent_one, opts=cross_options), 0, "Computed")
    readback("cross_project", cross)
    cross_ids = {t["sourceUid"]: t["taskId"] for t in cross["taskMap"]}
    assert not set(cross_ids.values()).intersection(identities.values())
    assert cross_ids == {uid: str(uuid.uuid5(uuid.UUID(OTHER_PROJECT), f"ScheduleDesk/MSPDI/Task/{uid}")) for uid in identities}
    assert cross["inputHash"] != first["inputHash"] and cross["coreOutputHash"] != first["coreOutputHash"]
    later_version = save("later-version.json", {**options, "scheduleVersionId": OTHER_VERSION})
    assert {t["sourceUid"]: t["taskId"] for t in verify("same_project_new_version", later_version)["taskMap"]} == identities

    failed = parent("Rejected-Output")
    failed_opts = save("exhausted-coverage.json", {**options, "anchor": "2026-11-02T23:59:30+08:00",
                                                   "targetFinish": "2026-11-03T00:00:00+08:00"})
    partial = reject("engine_failure_after_staged_request", failed, 2, opts=failed_opts)
    noncomputed = parsed(partial, 2, "Blocked")
    assert b"staged an unpublished request" in partial.stderr
    assert any(d["code"] == "A2_CALENDAR_COVERAGE" for d in noncomputed["result"]["diagnostics"])
    assert noncomputed["result"]["scopeResults"] == []
    assert noncomputed["snapshot"] is noncomputed["publishedDirectory"] is None

    for label, modify in (
        ("missing_anchor", lambda o: o.pop("anchor")),
        ("missing_target_uid", lambda o: o.pop("targetUid")),
        ("missing_target_finish", lambda o: o.pop("targetFinish")),
        ("wrong_anchor_offset", lambda o: o.update(anchor="2026-11-02T10:00:00")),
        ("wrong_target", lambda o: o.update(targetUid=404)),
        ("reversed_target", lambda o: o.update(targetFinish="2026-11-02T09:00:00+08:00")),
        ("production_origin", lambda o: o.update(dataOrigin="Production")),
        ("unknown_contract_field", lambda o: o.update(production=True)),
        ("empty_version", lambda o: o.update(scheduleVersionId=str(uuid.UUID(int=0)))),
    ):
        invalid = options.copy()
        modify(invalid)
        reject(label, failed, 3, opts=save(f"{label}.json", invalid))

    for label, modify in (
        ("rejected_review", lambda r: r["decisions"][0].update(status="Reject")),
        ("partial_review", lambda r: r["decisions"].pop()),
        ("wrong_decision", lambda r: r["decisions"][0].update(decisionKey="invented")),
        ("old_preview_policy", lambda r: r["binding"].update(planPolicyVersion="stale")),
        ("old_relationship_policy", lambda r: r["binding"]["relationships"].update(policyVersion="stale")),
        ("changed_dossier_hash", lambda r: r["binding"]["relationships"].update(dossierSha256="0" * 64)),
        ("production_review", lambda r: r.update(production=True)),
    ):
        invalid = json.loads(review.read_bytes())
        modify(invalid)
        parsed(reject(label, failed, 2, record=save(f"{label}.json", invalid)), 2, "ReviewRejected")

    bad_review = save("nested_duplicate_review.json",
                      review.read_bytes().replace(b'"status": "Confirm"', b'"status": "Reject", "status": "Confirm"', 1))
    assert bad_review.read_bytes() != review.read_bytes()
    reject("duplicate_review_field", failed, 3, record=bad_review)
    wrong_xml = save("ChangedSource/plan.xml", xml.read_bytes().replace(b"Synthetic C24 Plan", b"Synthetic C24 plan"))
    changed_cfg = json.loads(config.read_bytes())
    changed_cfg["coverageEnd"] = "2026-11-04T00:00:00+08:00"
    parsed(reject("same_name_changed_xml", failed, 2, source=wrong_xml), 2, "ReviewRejected")
    parsed(reject("same_name_changed_config", failed, 2, cfg=save("ChangedConfig/config.json", changed_cfg)), 2, "ReviewRejected")
    unknown_xml = save("Unsupported/plan.xml", xml.read_bytes().replace(b"<Manual>0</Manual>", b"<Manual>1</Manual>", 1))
    bad = parsed(reject("unsupported_semantics", failed, 2, source=unknown_xml), 2, "ReviewRejected")
    assert any(x["code"] == "LeafActivity" for x in bad["issues"])
    rejected_projection = save("claimed_projection.json", first["request"])
    reject("direct_json_refused", failed, 3, record=rejected_projection)
    reject("confirmation_required", failed, 64, confirmation="Production")

    existing_db = Path(committed["publishedDirectory"]) / "snapshot.sqlite3"
    existing_hash = sha(existing_db.read_bytes())
    assert commit("existing_database_path_refused", existing_db).returncode == 3
    assert sha(existing_db.read_bytes()) == existing_hash
    reject("existing_database_as_review_refused", failed, 3, record=existing_db)
    assert sha(existing_db.read_bytes()) == existing_hash
    invalid_location = failed / "absent" / "nested"
    assert commit("missing_output_parent", invalid_location).returncode == 3 and not invalid_location.exists()

    concurrent_parent = parent("Concurrent-Output")
    with ThreadPoolExecutor(max_workers=2) as pool:
        contenders = list(pool.map(lambda name: commit(name, concurrent_parent), ("race_a", "race_b")))
    assert sorted(x.returncode for x in contenders) == [0, 3]
    assert len(list(concurrent_parent.iterdir())) == 1
    readback("race_winner", parsed(next(x for x in contenders if x.returncode == 0), 0, "Computed"))

    current_inputs = inventory(inputs)
    assert all(current_inputs[name] == digest for name, digest in initial_inputs.items())
    assert not list(evidence.glob("**/.pilot-pending-*"))
    (evidence / "Immutability.json").write_text(json.dumps({
        "originalInputsBefore": initial_inputs, "allInputsAfter": current_inputs, "rejectedOutputChecks": input_hashes,
    }, indent=2), encoding="utf-8")
    print(f"PASS {len(calls)} pilot CLI invocations and four independent read-only SQLite reconciliations.")


if __name__ == "__main__":
    main()
