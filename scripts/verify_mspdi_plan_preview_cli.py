"""Exercise the complete MSPDI plan preview through the Release CLI with synthetic files."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys


def sha(data):
    return hashlib.sha256(data).hexdigest()


def link(uid):
    return (
        f"<PredecessorLink><PredecessorUID>{uid}</PredecessorUID><Type>1</Type>"
        "<CrossProject>0</CrossProject><LinkLag>0</LinkLag></PredecessorLink>"
    )


def fixture():
    week = "\n".join(
        f"   <WeekDay><DayType>{day}</DayType><DayWorking>1</DayWorking><WorkingTimes>"
        "<WorkingTime><FromTime>00:00:00</FromTime><ToTime>08:00:00</ToTime></WorkingTime>"
        "<WorkingTime><FromTime>08:00:00</FromTime><ToTime>24:00:00</ToTime></WorkingTime>"
        "</WorkingTimes></WeekDay>"
        for day in range(1, 8)
    )
    tasks = []
    for uid, start, finish, duration, predecessor in (
        (7, "01:02:33", "01:02:40", "PT7S", 42),
        (42, "00:01:30", "01:02:33", "PT1H1M3S", 99),
        (99, "00:00:00", "00:01:30", "PT1M30S", None),
    ):
        tasks.append(
            f"  <Task><UID>{uid}</UID><Name>Activity {uid}</Name><Summary>0</Summary>"
            f"<Manual>0</Manual><CalendarUID>17</CalendarUID>\n"
            f"   <Start>2026-11-02T{start}+08:00</Start><Finish>2026-11-02T{finish}+08:00</Finish>"
            f"<Duration>{duration}</Duration>\n"
            f"   {link(predecessor) if predecessor else ''}</Task>"
        )
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        '<Project xmlns="http://schemas.microsoft.com/project"><SaveVersion>14</SaveVersion>\n'
        " <Name>Synthetic C24 Plan</Name><CalendarUID>17</CalendarUID>\n"
        " <Calendars><Calendar><UID>17</UID><Name>Continuous Test Calendar</Name>"
        "<IsBaseCalendar>1</IsBaseCalendar><BaseCalendarUID>-1</BaseCalendarUID><WeekDays>\n"
        f"{week}\n </WeekDays></Calendar></Calendars>\n"
        f" <Tasks>\n{chr(10).join(tasks)}\n </Tasks>\n</Project>\n"
    )


def main():
    cli, output = (Path(x).resolve() for x in sys.argv[1:])
    output.mkdir()
    inputs = output / "Inputs"
    runs = output / "Runs"
    inputs.mkdir()
    runs.mkdir()
    results = []

    def save(name, data):
        path = inputs / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data if isinstance(data, bytes) else data.encode("utf-8"))
        return path

    def save_json(name, data):
        return save(name, json.dumps(data, indent=2) + "\n")

    def inventory():
        return {p.relative_to(inputs).as_posix(): sha(p.read_bytes()) for p in sorted(inputs.rglob("*")) if p.is_file()}

    def run(name, expected, *args):
        command = ["dotnet", str(cli), *map(str, args)]
        before = inventory()
        result = subprocess.run(command, cwd=inputs, capture_output=True, timeout=45)
        after = inventory()
        (runs / f"{name}.stdout").write_bytes(result.stdout)
        (runs / f"{name}.stderr").write_bytes(result.stderr)
        (runs / f"{name}.json").write_text(json.dumps({
            "args": command, "actualExit": result.returncode, "expectedExit": expected,
            "inputSha256Before": before, "inputSha256After": after,
        }, indent=2), encoding="utf-8")
        assert result.returncode == expected, (name, result.returncode, result.stderr, result.stdout[:2400])
        assert before == after, name
        results.append(name)
        return result.stdout

    def report(data, ready=False):
        value = json.loads(data)
        assert value["executable"] is value["production"] is value["scheduleImportReady"] is False
        assert value["planPreviewReady"] is ready
        assert (value["plan"] is not None) is ready
        return value

    source = fixture()
    xml = save("plan.xml", source)
    profile = {
        "offset": "+08:00", "calendar": "C24", "calendarUid": 17,
        "coverageStart": "2026-11-02T00:00:00+08:00", "coverageEnd": "2026-11-03T00:00:00+08:00",
    }
    config = save_json("config.json", profile)
    dossier_data = run("regenerated_dossier", 0, "dossier", xml)
    dossier = save("dossier.json", dossier_data)
    dossier_json = json.loads(dossier_data)
    assert dossier_json["decisions"] and all(x["approvalStatus"] == "Unreviewed" for x in dossier_json["decisions"])
    start = report(run("unreviewed", 2, "plan-inspect", xml, config))
    binding = start["binding"]
    assert binding["configurationSha256"] == sha(config.read_bytes())
    assert binding["relationships"]["sourceSha256"] == sha(xml.read_bytes())
    assert binding["relationships"]["dossierSha256"] == sha(dossier_data)
    assert len(start["reviewCandidates"]) == 24 and not start["issues"], start["issues"]
    keys = [x["decisionKey"] for x in start["reviewCandidates"]]

    def record(name, status, selected, expected=0, configured=config):
        return run(name, expected, "plan-record", xml, configured, start["reviewChallenge"], status,
                   "Synthetic reviewer", *selected)

    record("record_partial", "Confirm", keys[:-1], 3)
    record("record_duplicate_key", "Confirm", [*keys[:-1], keys[0]], 3)
    confirmed = record("record_confirm", "Confirm", keys)
    review = save("confirmed.json", confirmed)
    reviewed = json.loads(confirmed)
    assert reviewed["binding"] == binding and reviewed["executable"] is reviewed["production"] is False
    assert {x["decisionKey"] for x in reviewed["decisions"]} == set(keys)
    rejected = save("rejected.json", record("record_reject", "Reject", keys))
    assert report(run("checked_rejection", 2, "plan-check", xml, config, rejected))["reviewErrors"]

    approved = run("confirmed_plan", 0, "plan-check", xml, config, review, dossier)
    assert approved == run("confirmed_plan_repeat", 0, "plan-check", xml, config, review)
    plan = report(approved, ready=True)["plan"]
    assert plan["name"] == "Synthetic C24 Plan" and plan["saveVersion"] == "14"
    assert plan["saveVersionSource"]["path"] == "/Project/SaveVersion"
    assert plan["nameSource"] == {"path": "/Project/Name", "line": 3, "column": 3}
    calendar = plan["calendar"]
    assert {k: calendar[k] for k in ("uid", "name", "kind", "fixedOffset", "coverageStart",
            "coverageEnd", "dailyStartSecond", "dailyEndSecond")} == {
        "uid": 17, "name": "Continuous Test Calendar", "kind": "C24", "fixedOffset": "+08:00",
        "coverageStart": "2026-11-02T00:00:00+08:00", "coverageEnd": "2026-11-03T00:00:00+08:00",
        "dailyStartSecond": 0, "dailyEndSecond": 86400,
    }
    assert calendar["definitionSource"]["path"] == "/Project/Calendars/Calendar[1]"
    assert calendar["projectReferenceSource"]["path"] == "/Project/CalendarUID"
    expected = [
        (7, 7, "PT7S", "01:02:33", "01:02:40", "17:02:33", "17:02:40"),
        (42, 3663, "PT1H1M3S", "00:01:30", "01:02:33", "16:01:30", "17:02:33"),
        (99, 90, "PT1M30S", "00:00:00", "00:01:30", "16:00:00", "16:01:30"),
    ]
    assert len(plan["activities"]) == len(expected)
    for index, (activity, row) in enumerate(zip(plan["activities"], expected), 1):
        uid, seconds, raw, start_time, finish_time, utc_start, utc_finish = row
        assert (activity["sourceUid"], activity["durationSeconds"], activity["durationSourceValue"],
                activity["calendarUid"], activity["name"]) == (uid, seconds, raw, 17, f"Activity {uid}")
        path = f"/Project/Tasks/Task[{index}]"
        assert activity["uidSource"]["path"] == path + "/UID"
        assert activity["nameSource"]["path"] == path + "/Name"
        assert activity["calendarSource"]["path"] == path + "/CalendarUID"
        assert activity["durationSource"]["path"] == path + "/Duration"
        for field, tag, local, utc in (
            ("recordedStart", "Start", start_time, utc_start), ("recordedFinish", "Finish", finish_time, utc_finish)
        ):
            assert activity[field]["sourceValue"] == f"2026-11-02T{local}+08:00"
            assert activity[field]["utc"] == f"2026-11-01T{utc}Z"
            assert activity[field]["source"]["path"] == path + "/" + tag
            assert activity[field]["source"]["line"] == 12 + 3 * index
    assert [(x["predecessorUid"], x["successorUid"], x["type"], x["lag"], x["sourcePath"], x["line"], x["column"])
            for x in plan["relations"]] == [
        (42, 7, "FS", 0, "/Project/Tasks/Task[1]/PredecessorLink[1]", 16, 5),
        (99, 42, "FS", 0, "/Project/Tasks/Task[2]/PredecessorLink[1]", 19, 5),
    ], plan["relations"]

    # Independently run B on the same source and verify the whole plan uses the same B projection.
    b = json.loads(run("existing_b_inspect", 2, "preview-inspect", xml))
    b_record = save("b-review.json", run("existing_b_record", 0, "preview-record", xml,
                                        binding["relationships"]["dossierSha256"], "Confirm", "Synthetic reviewer",
                                        *(x["decisionKey"] for x in b["reviewCandidates"])))
    assert json.loads(run("existing_b_check", 0, "preview-check", xml, b_record))["relations"] == plan["relations"]

    changed_xml = save("ChangedSource/plan.xml", source.replace("Synthetic C24 Plan", "Synthetic C24 plan"))
    assert sum(a != b for a, b in zip(xml.read_bytes(), changed_xml.read_bytes())) == 1
    changed_config = save_json("ChangedConfig/config.json", {**profile, "coverageEnd": "2026-11-04T00:00:00+08:00"})
    record("record_stale_configuration", "Confirm", keys, 3, configured=changed_config)
    for label, xml_arg, cfg_arg in (("changed_xml", changed_xml, config), ("changed_config", xml, changed_config)):
        refused = report(run(label, 2, "plan-check", xml_arg, cfg_arg, review))
        assert any("binding differs" in x for x in refused["reviewErrors"])

    for label, mutate, reason in (
        ("partial_review", lambda r: r["decisions"].pop(), "Missing decision key"),
        ("duplicated_decision", lambda r: r["decisions"].append(r["decisions"][0]), "Duplicate decision key"),
        ("extra_decision", lambda r: r["decisions"].append({"decisionKey": "invented", "status": "Confirm"}), "Unknown decision"),
        ("unreviewed_entry", lambda r: r["decisions"][-1].update(status="Unreviewed"), "Unreviewed"),
        ("stale_plan_version", lambda r: r["binding"].update(planPolicyVersion="stale"), "binding differs"),
        ("stale_b_version", lambda r: r["binding"]["relationships"].update(policyVersion="stale"), "binding differs"),
        ("stale_a_version", lambda r: r["binding"].update(priorReviewPolicyVersion="stale"), "binding differs"),
        ("false_dossier_digest", lambda r: r["binding"]["relationships"].update(dossierSha256="0" * 64), "binding differs"),
        ("claimed_production", lambda r: r.update(production=True), "non-production"),
    ):
        edited = json.loads(confirmed)
        mutate(edited)
        path = save_json(f"{label}.json", edited)
        assert any(reason in x for x in report(run(label, 2, "plan-check", xml, config, path))["reviewErrors"])

    tampered = save("tampered_dossier.json", dossier_data + b" ")
    assert report(run("edited_dossier", 2, "plan-check", xml, config, review, tampered))["reviewErrors"]
    nested_review = save("nested_duplicate_review.json", confirmed.replace(b'"status": "Confirm"', b'"status": "Reject", "status": "Confirm"', 1))
    run("nested_duplicate_review", 3, "plan-check", xml, config, nested_review)
    nested_binding = save("nested_duplicate_binding.json", confirmed.replace(b'"sourceSha256":', b'"sourceSha256": "stale", "sourceSha256":', 1))
    run("nested_duplicate_binding", 3, "plan-check", xml, config, nested_binding)
    global_true = save_json("global_true.json", {"approved": True})
    run("global_true", 3, "plan-check", xml, config, global_true)
    duplicate_cfg = save("duplicate_config.json", config.read_bytes().replace(b'"calendarUid":', b'"calendarUid": 18, "calendarUid":', 1))
    run("duplicate_config", 3, "plan-inspect", xml, duplicate_cfg)
    for label, changes, code in (
        ("wrong_config_uid", {"calendarUid": 18}, "CalendarReference"),
        ("wrong_config_offset", {"offset": "+09:00"}, "Configuration"),
        ("wrong_coverage", {"coverageStart": "2026-11-02T00:01:00+08:00"}, "Coverage"),
        ("reversed_coverage", {"coverageEnd": profile["coverageStart"]}, "Coverage"),
    ):
        bad_config = save_json(f"{label}.json", {**profile, **changes})
        failure = report(run(label, 2, "plan-inspect", xml, bad_config))
        assert any(issue["code"] == code for issue in failure["issues"]), failure

    mutations = (
        ("mixed_unknown_type", "<Type>1</Type>", "<Type>4</Type>", "RelationshipGate", "/Type"),
        ("mixed_nonzero_lag", "<LinkLag>0</LinkLag>", "<LinkLag>10</LinkLag>", "RelationshipGate", "PredecessorLink"),
        ("missing_lag", "<LinkLag>0</LinkLag>", "", "RelationshipGate", "PredecessorLink"),
        ("duplicate_relation_field", "<LinkLag>0</LinkLag>", "<LinkLag>0</LinkLag><LinkLag>0</LinkLag>", "RelationshipGate", "PredecessorLink"),
        ("cross_project", "<CrossProject>0</CrossProject>", "<CrossProject>1</CrossProject>", "RelationshipGate", "PredecessorLink"),
        ("dangling_uid", "<PredecessorUID>42</PredecessorUID>", "<PredecessorUID>18</PredecessorUID>", "RelationshipGate", "PredecessorLink"),
        ("cycle", "   </Task>", f"   {link(7)}</Task>", "RelationshipGate", "PredecessorLink"),
        ("workdays", "PT7S", "P1D", "Duration", "/Duration"),
        ("fractional_seconds", "PT7S", "PT7.5S", "Duration", "/Duration"),
        ("overflow_duration", "PT7S", "PT9223372036854775807H", "Duration", "/Duration"),
        ("duration_mismatch", "PT7S", "PT8S", "DurationMismatch", "/Duration"),
        ("missing_offset", "01:02:40+08:00", "01:02:40", "DateOffset", "/Finish"),
        ("wrong_offset", "01:02:40+08:00", "01:02:40+09:00", "DateOffset", "/Finish"),
        ("reverse_dates", "01:02:40+08:00", "01:02:00+08:00", "DateOrder", "/Finish"),
        ("calendar_exception", "</WeekDays>", "</WeekDays><Exceptions/>", "UnsupportedField", "/Exceptions"),
        ("calendar_workweek_override", "</WeekDays>", "</WeekDays><WorkWeeks/>", "UnsupportedField", "/WorkWeeks"),
        ("calendar_gap", "<FromTime>08:00:00", "<FromTime>08:00:01", "CalendarCoverage", "/WorkingTime[2]"),
        ("calendar_short_day", "<ToTime>24:00:00", "<ToTime>23:59:59", "CalendarCoverage", "/WorkingTimes"),
        ("calendar_duplicate_day", "<DayType>2</DayType>", "<DayType>1</DayType>", "CalendarDay", "/DayType"),
        ("calendar_definition_uid", "<UID>17</UID>", "<UID>18</UID>", "CalendarReference", "/Calendar[1]/UID"),
        ("task_reference_uid", "<Manual>0</Manual><CalendarUID>17", "<Manual>0</Manual><CalendarUID>18", "CalendarReference", "/Task[1]/CalendarUID"),
        ("constraint", "<Duration>PT7S</Duration>", "<Duration>PT7S</Duration><ConstraintType>0</ConstraintType>", "UnsupportedField", "/ConstraintType"),
        ("actual_progress", "<Duration>PT7S</Duration>", "<Duration>PT7S</Duration><PercentComplete>50</PercentComplete>", "UnsupportedField", "/PercentComplete"),
        ("manual_schedule", "<Manual>0</Manual>", "<Manual>1</Manual>", "LeafActivity", "/Manual"),
        ("summary", "<Summary>0</Summary>", "<Summary>1</Summary>", "LeafActivity", "/Summary"),
        ("external_activity", "<Summary>0</Summary>", "<Summary>0</Summary><ExternalTask>1</ExternalTask>", "LeafActivity", "/ExternalTask"),
        ("subproject", "<Summary>0</Summary>", "<Summary>0</Summary><IsSubproject>1</IsSubproject>", "LeafActivity", "/IsSubproject"),
        ("duplicate_uid", "<UID>42</UID>", "<UID>7</UID>", "Identity", "/UID"),
        ("repeat_task_start", "<Start>2026-11-02T01:02:33+08:00</Start>", "<Start>2026-11-02T01:02:33+08:00</Start>" * 2, "DuplicateField", "/Start"),
        ("nested_unknown_extension", "<Duration>PT7S</Duration>", '<Duration xmlns:x="urn:test"><x:Extension/>PT7S</Duration>', "NonScalar", "/Duration"),
        ("unknown_task_field", "<Manual>0</Manual>", "<Manual>0</Manual><UnknownBusinessField>1</UnknownBusinessField>", "UnsupportedField", "/UnknownBusinessField"),
        ("unsupported_save_version", "<SaveVersion>14</SaveVersion>", "<SaveVersion>99</SaveVersion>", "SaveVersion", "/SaveVersion"),
        ("recorded_fs_order", "01:02:33+08:00</Start><Finish>2026-11-02T01:02:40", "01:02:32+08:00</Start><Finish>2026-11-02T01:02:39", "RecordedRelationshipOrder", "/PredecessorLink"),
        ("resources", "</Project>", "<Resources/></Project>", "UnsupportedField", "/Resources"),
    )
    for name, old, new, code, path_part in mutations:
        assert old in source
        bad_xml = save(f"{name}.xml", source.replace(old, new, 1))
        failure = report(run(name, 2, "plan-inspect", bad_xml, config))
        assert not failure["reviewCandidates"]
        assert any(x["code"] == code and path_part in x["source"]["path"] for x in failure["issues"]), (name, failure)
        if name in ("mixed_unknown_type", "cycle", "calendar_exception", "constraint"):
            forged = save_json(f"{name}_claimed_confirmed.json", {**reviewed, "binding": failure["binding"]})
            checked = report(run(f"{name}_claimed_confirmed", 2, "plan-check", bad_xml, config, forged))
            assert checked["issues"]

    print(f"PASS {len(results)} real CLI invocations; source, configuration, dossier and review input hashes unchanged.")


if __name__ == "__main__":
    main()
