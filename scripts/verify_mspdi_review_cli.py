"""Exercise the shipped read-only CLI on copied synthetic inputs."""
import copy
import json
from pathlib import Path
import shutil
import subprocess
import sys

cli, samples, evidence = map(lambda s: Path(s).resolve(), sys.argv[1:])
work = evidence / "Cases"
work.mkdir(exist_ok=False)
base = Path(shutil.copyfile(samples / "mapping-gate-basic.xml", work / "basic.xml"))
blocked = Path(shutil.copyfile(samples / "mapping-gate-duplicate-uid.xml", work / "blocked.xml"))
clean = work / "clean.xml"
clean.write_text('<Project xmlns="http://schemas.microsoft.com/project"><Name>Synthetic</Name>'
                 '<Tasks><Task><UID>1</UID><Name>Sample</Name></Task></Tasks></Project>', encoding="utf-8")


def run(name, code, *args):
    before = {str(p.relative_to(work)): p.read_bytes() for p in work.rglob('*') if p.is_file()}
    command = ["dotnet", str(cli), *map(str, args)]
    proc = subprocess.run(command, cwd=work, capture_output=True, timeout=30)
    (evidence / f"{name}.stdout").write_bytes(proc.stdout)
    (evidence / f"{name}.stderr").write_bytes(proc.stderr)
    (evidence / f"{name}.exit.txt").write_text(f"{proc.returncode}\n", encoding="ascii")
    if proc.returncode != code:
        raise AssertionError((name, code, proc.returncode, proc.stderr))
    if before != {str(p.relative_to(work)): p.read_bytes() for p in work.rglob('*') if p.is_file()}:
        raise AssertionError(f"{name}: the CLI wrote to its working directory")
    if code == 2:
        result = json.loads(proc.stdout)
        if any(result[k] is not False for k in ("readyForReadOnlyPreview", "executable", "production")):
            raise AssertionError(name)
    return proc.stdout


def put(name, obj):
    p = work / name
    p.write_text(json.dumps(obj), encoding="utf-8")
    return p


def record(xml, name):
    report = json.loads(run(name + "-inspect", 2, "inspect", xml))
    digest = report["binding"]["dossierSha256"]
    key = next(x["decisionKey"] for x in report["findings"] if x["ruleId"] == "MAP-SOURCE-PREVIEW")
    review = json.loads(run(name + "-record", 0, "record", xml, digest, key, "Confirm", "Synthetic reviewer"))
    return report, key, review


run("clean", 2, "inspect", clean)
report, key, review = record(base, "basic")
run("unsupported-record", 3, "record", base, report["binding"]["dossierSha256"],
    next(x["decisionKey"] for x in report["findings"] if x["outcome"] == "Unsupported"),
    "Confirm", "Synthetic reviewer")
if run("determinism", 2, "inspect", base) != (evidence / "basic-inspect.stdout").read_bytes():
    raise AssertionError("inspect is not deterministic")
original = work / "original.json"
original.write_bytes(run("authority", 0, "dossier", base))
path = put("review.json", review)
result = json.loads(run("confirmed", 2, "check", base, path, original))
if not any(x["decisionKey"] == key and x["outcome"] == "Confirmed" for x in result["findings"]):
    raise AssertionError("confirmation was not bound")
for name, change, message in [
    ("missing", lambda x: x["decisions"].pop(), "Missing decision key"),
    ("duplicate-key", lambda x: x["decisions"].append(x["decisions"][0]), "Duplicate decision key"),
    ("unknown-key", lambda x: x["decisions"].append({"decisionKey": "alien", "status": "Confirm"}), "Unknown decision key"),
    ("unknown-status", lambda x: x["decisions"][0].update(status="Approved"), "Unknown review status"),
    ("version", lambda x: x["binding"].update(ruleVersion="forged"), "Review binding differs"),
]:
    variant = copy.deepcopy(review)
    change(variant)
    output = run(name, 2, "check", base, put(name + ".json", variant))
    if message.encode() not in output:
        raise AssertionError(name)

reject = copy.deepcopy(review)
next(x for x in reject["decisions"] if x["decisionKey"] == key)["status"] = "Reject"
if b'"outcome": "Rejected"' not in run("reject", 2, "check", base, put("reject.json", reject)):
    raise AssertionError("rejection missing")
for name, data in [("malformed", "{"), ("duplicate-property", json.dumps(review).replace(
        '"reviewerLabel":', '"reviewerLabel":"spoof","reviewerLabel":', 1))]:
    invalid = work / (name + ".json")
    invalid.write_text(data, encoding="utf-8")
    run(name, 3, "check", base, invalid)

forged = json.loads(original.read_bytes())
forged["approved"] = True
if b"Dossier bytes differ" not in run("tampered-dossier", 2, "check", base, path, put("tampered.json", forged)):
    raise AssertionError("tampered dossier accepted")

replacement = work / "Replacement"
replacement.mkdir()
changed = replacement / base.name
changed.write_bytes(base.read_bytes() + b" ")
if b"Review binding differs" not in run("same-name-byte-change", 2, "check", changed, path):
    raise AssertionError("changed source accepted")
_, _, blocked_review = record(blocked, "blocked")
for row in blocked_review["decisions"]:
    row["status"] = "Confirm"
if b"Authoritative source or mapping gate is blocked" not in run(
        "blocked-confirm-all", 2, "check", blocked, put("blocked-forged-review.json", blocked_review)):
    raise AssertionError("blocked source accepted")
print("PASS: real CLI responses, determinism, and synthetic input/output immutability")
