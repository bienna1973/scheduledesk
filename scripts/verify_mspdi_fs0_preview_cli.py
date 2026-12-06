"""Run the actual .NET CLI against generated, synthetic MSPDI and review records."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys


def link(uid, kind=1, lag=0, cross=0, extra=""):
    lag_field = "" if lag is None else f"<LinkLag>{lag}</LinkLag>"
    cross_field = "" if cross is None else f"<CrossProject>{cross}</CrossProject>"
    return (f"<PredecessorLink><PredecessorUID>{uid}</PredecessorUID><Type>{kind}</Type>"
            f"{lag_field}{cross_field}{extra}</PredecessorLink>")


def project(first=None, second=None, last="", extra_task="", last_uid="99"):
    first = link(42) if first is None else first
    second = link(99, extra="<LagFormat/>") if second is None else second
    tasks = [(7, first), (42, second), (last_uid, last)]
    fields = ("<Name>Synthetic activity</Name><Start>2026-11-02T08:00:00</Start>"
              "<Finish>2026-11-02T17:00:00</Finish><Duration>PT8H0M0S</Duration>")
    rows = "\n".join(f"  <Task><UID>{uid}</UID><Summary>0</Summary>{fields}\n    {edges}</Task>"
                     for uid, edges in tasks)
    return ('<?xml version="1.0" encoding="UTF-8"?>\n'
            '<Project xmlns="http://schemas.microsoft.com/project"><Name>Synthetic FS0</Name>\n'
            f'<Tasks>\n{rows}\n{extra_task}</Tasks></Project>\n')


def main():
    cli, directory = map(lambda value: Path(value).resolve(), sys.argv[1:])
    directory.mkdir()
    inputs = directory / "Inputs"
    logs = directory / "Runs"
    inputs.mkdir()
    logs.mkdir()
    results = []

    def write(name, content):
        path = inputs / name
        path.write_bytes(content.encode("utf-8"))
        return path

    def run(name, expected, *args):
        command = ["dotnet", str(cli), *map(str, args)]
        before = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in inputs.rglob("*") if p.is_file()}
        result = subprocess.run(command, cwd=inputs, capture_output=True, timeout=45)
        (logs / f"{name}.stdout").write_bytes(result.stdout)
        (logs / f"{name}.stderr").write_bytes(result.stderr)
        (logs / f"{name}.json").write_text(
            json.dumps({"command": command, "exit": result.returncode, "expected": expected}, indent=2),
            encoding="utf-8")
        assert result.returncode == expected, (name, result.returncode, result.stderr, result.stdout[:1600])
        after = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in inputs.rglob("*") if p.is_file()}
        assert before == after, name
        results.append(name)
        return result.stdout

    def report(data, ready=False):
        value = json.loads(data)
        for field in ("executable", "production", "scheduleImportReady"):
            assert value[field] is False, field
        assert value["relationshipPreviewReady"] is ready
        assert bool(value["relations"]) is ready
        assert "Calendars" in value["unmapped"]
        return value

    xml = write("fs0.xml", project())
    dossier_data = run("legacy_dossier", 0, "dossier", xml)
    dossier = write("dossier.json", dossier_data.decode("utf-8"))
    assert all(x["approvalStatus"] == "Unreviewed" for x in json.loads(dossier_data)["decisions"])
    initial = report(run("inspect_unreviewed", 2, "preview-inspect", xml))
    binding = initial["binding"]
    assert binding["sourceSha256"] == hashlib.sha256(xml.read_bytes()).hexdigest()
    assert binding["dossierSha256"] == hashlib.sha256(dossier_data).hexdigest()
    keys = [x["decisionKey"] for x in initial["reviewCandidates"]]
    digest = binding["dossierSha256"]

    def record(label, direction, decision_keys, expected=0):
        return run(label, expected, "preview-record", xml, digest, direction,
                   "Synthetic reviewer", *decision_keys)

    record("record_incomplete", "Confirm", keys[:1], 3)
    record("record_duplicates", "Confirm", [keys[0], keys[0]], 3)
    confirm = record("record_confirm", "Confirm", keys)
    reviewed = json.loads(confirm)
    assert reviewed["executable"] is reviewed["production"] is False
    review = write("confirmed.json", confirm.decode("utf-8"))
    rejected = write("rejected.json", record("record_reject", "Reject", keys).decode("utf-8"))
    data = run("confirmed_preview", 0, "preview-check", xml, review, dossier)
    assert data == run("confirmed_repeat", 0, "preview-check", xml, review)
    rows = report(data, ready=True)["relations"]
    assert [(x["predecessorUid"], x["successorUid"], x["type"], x["lag"], x["sourcePath"],
             x["line"], x["column"]) for x in rows] == [
        (42, 7, "FS", 0, "/Project/Tasks/Task[1]/PredecessorLink[1]", 5, 6),
        (99, 42, "FS", 0, "/Project/Tasks/Task[2]/PredecessorLink[1]", 7, 6),
    ], rows
    assert [x["decisionKey"] for x in rows] == keys
    assert any("Reject" in x for x in report(run("checked_rejection", 2, "preview-check", xml, rejected))["reviewErrors"])

    for name, mutate, reason in (
        ("missing_key", lambda r: r["decisions"].pop(), "Missing decision key"),
        ("duplicate_key", lambda r: r["decisions"].append(r["decisions"][0]), "Duplicate decision key"),
        ("unknown_key", lambda r: r["decisions"].append({"decisionKey": "extra", "status": "Confirm"}), "Unknown decision key"),
        ("unknown_status", lambda r: r["decisions"][0].update(status="Approve"), "must be Confirm"),
        ("expired_policy", lambda r: r["binding"].update(policyVersion="old"), "binding differs"),
        ("wrong_dossier_digest", lambda r: r["binding"].update(dossierSha256="0" * 64), "binding differs"),
        ("claimed_production", lambda r: r.update(production=True), "non-production"),
    ):
        edited = json.loads(confirm)
        mutate(edited)
        malformed = write(f"{name}.json", json.dumps(edited))
        output = report(run(name, 2, "preview-check", xml, malformed))
        assert any(reason in x for x in output["reviewErrors"]), (name, output)

    for name, contents in (
        ("invalid_review", "{"),
        ("duplicate_property", confirm.decode("utf-8").replace('"production": false', '"production": true, "production": false')),
        ("null_decisions", json.dumps({**reviewed, "decisions": None})),
    ):
        malformed = write(f"{name}.json", contents)
        run(name, 3, "preview-check", xml, malformed)

    changed = write("changed_dossier.json", dossier_data.decode("utf-8") + " ")
    assert report(run("tampered_dossier", 2, "preview-check", xml, review, changed))["reviewErrors"]
    (inputs / "Changed").mkdir()
    # Use the same base name while changing exactly one input byte.
    changed_xml = inputs / "Changed" / xml.name
    changed_xml.write_bytes(xml.read_bytes().replace(b"Synthetic FS0", b"Synthetic FS1"))
    assert report(run("same_name_changed_bytes", 2, "preview-check", changed_xml, review))["reviewErrors"]

    for name, contents, reason in (
        ("mixed_type", project(second=link(99, kind=3)), "Type=1"),
        ("missing_lag", project(second=link(99, lag=None)), "LinkLag=0"),
        ("nonzero_lag", project(second=link(99, lag=1)), "LinkLag=0"),
        ("nonempty_format", project(second=link(99, extra="<LagFormat>7</LagFormat>")), "LagFormat"),
        ("cross_project", project(second=link(99, cross=1)), "CrossProject=0"),
        ("missing_cross_project", project(second=link(99, cross=None)), "CrossProject=0"),
        ("cycle", project(last=link(7)), "MSPDI-LINK-CYCLE"),
        ("self", project(second=link(42)), "distinct"),
        ("dangling", project(second=link(123)), "distinct"),
        ("duplicate_link", project(second=link(99) + link(99)), "Duplicate predecessor"),
        ("duplicate_field", project(second=link(99, extra="<LinkLag>0</LinkLag>")), "duplicated"),
        ("unknown_field", project(second=link(99, extra="<ExternalProject>unknown</ExternalProject>")), "Unknown"),
        ("attribute", project(second=link(99).replace("<PredecessorLink>", '<PredecessorLink other="1">')), "Unknown"),
        ("foreign_link", project(second=link(99).replace("<PredecessorLink>", '<PredecessorLink xmlns="urn:test">')), "foreign-namespace"),
        ("ambiguous_uid", project(last_uid="099"), "noncanonical"),
        ("summary_endpoint", project().replace("<UID>99</UID><Summary>0", "<UID>99</UID><Summary>1"), "local leaf"),
        ("external_endpoint", project(last="<ExternalTask>1</ExternalTask>"), "local leaf"),
        ("case_variant_link", project(last=link(7).replace("PredecessorLink", "predecessorlink")), "Misplaced"),
        ("case_variant_uid", project(last="<uid>99</uid>"), "noncanonical"),
        ("duplicate_summary", project(last="<Summary>0</Summary>"), "local leaf"),
        ("outline_parent", project(last="<OutlineNumber>1</OutlineNumber>",
            extra_task="<Task><UID>100</UID><Summary>0</Summary><OutlineNumber>1.1</OutlineNumber></Task>"), "local leaf"),
        ("no_links", project(first="", second=""), "No supported"),
        ("invalid_source", project().replace("</Tasks>", ""), "MSPDI-XML"),
    ):
        bad_xml = write(f"{name}.xml", contents)
        failure = report(run(name, 2, "preview-inspect", bad_xml))
        assert not failure["reviewCandidates"] and any(reason in x["reason"] for x in failure["findings"]), (name, failure)
        if name in ("mixed_type", "cycle"):
            forged = {**reviewed, "binding": failure["binding"]}
            forged_path = write(f"{name}_claimed_confirmed.json", json.dumps(forged))
            assert report(run(f"{name}_claimed_confirmed", 2, "preview-check", bad_xml, forged_path))["findings"]

    print(f"PASS {len(results)} real CLI invocations; source and review inputs unchanged.")


if __name__ == "__main__":
    main()
